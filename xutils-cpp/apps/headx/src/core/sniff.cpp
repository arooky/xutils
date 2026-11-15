#include "sniff.hpp"

#include "fsx.hpp"
#include "pe_deep.hpp"
#include "png_chunks.hpp"
#include "macho_load_commands.hpp"
#include "wasm_sections.hpp"
#include "zip_cd.hpp"

#include <algorithm>
#include <bit>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <filesystem>
#include <format>
#include <fstream>
#include <istream>
#include <limits>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace headx::core {
namespace {

std::uint16_t le16(std::span<const unsigned char> b, std::size_t off) {
    return static_cast<std::uint16_t>(b[off] | (static_cast<unsigned>(b[off + 1]) << 8));
}

std::uint16_t be16(std::span<const unsigned char> b, std::size_t off) {
    return static_cast<std::uint16_t>((static_cast<unsigned>(b[off]) << 8) | b[off + 1]);
}

std::uint32_t le32(std::span<const unsigned char> b, std::size_t off) {
    return static_cast<std::uint32_t>(b[off] | (static_cast<unsigned>(b[off + 1]) << 8) |
                                      (static_cast<unsigned>(b[off + 2]) << 16) |
                                      (static_cast<unsigned>(b[off + 3]) << 24));
}

std::int32_t le_i32(std::span<const unsigned char> b, std::size_t off) {
    return std::bit_cast<std::int32_t>(le32(b, off));
}

std::uint32_t be32(std::span<const unsigned char> b, std::size_t off) {
    return (static_cast<std::uint32_t>(b[off]) << 24) | (static_cast<std::uint32_t>(b[off + 1]) << 16) |
           (static_cast<std::uint32_t>(b[off + 2]) << 8) | static_cast<std::uint32_t>(b[off + 3]);
}

bool starts_with(std::span<const unsigned char> b, std::string_view s) {
    if (b.size() < s.size()) {
        return false;
    }
    return std::memcmp(b.data(), s.data(), s.size()) == 0;
}

bool starts_with_bytes(std::span<const unsigned char> b, std::initializer_list<unsigned char> sig) {
    if (b.size() < sig.size()) {
        return false;
    }
    return std::equal(sig.begin(), sig.end(), b.begin());
}

std::string to_hex(std::span<const unsigned char> b, std::size_t max_n) {
    static constexpr char kDigits[] = "0123456789abcdef";
    const std::size_t n = std::min(max_n, b.size());
    std::string out;
    out.resize(n * 2);
    for (std::size_t i = 0; i < n; ++i) {
        out[i * 2] = kDigits[b[i] >> 4];
        out[i * 2 + 1] = kDigits[b[i] & 0x0f];
    }
    return out;
}

std::string hex_u16(std::uint16_t v) {
    static constexpr char kDigits[] = "0123456789abcdef";
    std::string s = "0x";
    s.push_back(kDigits[(v >> 12) & 0xf]);
    s.push_back(kDigits[(v >> 8) & 0xf]);
    s.push_back(kDigits[(v >> 4) & 0xf]);
    s.push_back(kDigits[v & 0xf]);
    return s;
}

std::string hex_u32(std::uint32_t v) {
    static constexpr char kDigits[] = "0123456789abcdef";
    std::string s = "0x";
    for (int i = 28; i >= 0; i -= 4) {
        s.push_back(kDigits[(v >> i) & 0xf]);
    }
    return s;
}

std::string pe_machine_name(std::uint16_t m) {
    switch (m) {
        case 0x014c:
            return "i386";
        case 0x8664:
            return "x64";
        case 0xaa64:
            return "arm64";
        case 0x01c0:
        case 0x01c4:
            return "arm";
        default:
            return hex_u16(m);
    }
}

std::string elf_machine_name(std::uint16_t m) {
    switch (m) {
        case 3:
            return "i386";
        case 62:
            return "x64";
        case 40:
            return "arm";
        case 183:
            return "arm64";
        default:
            return hex_u16(m);
    }
}

std::string elf_type_name(std::uint16_t t) {
    switch (t) {
        case 1:
            return "rel";
        case 2:
            return "exec";
        case 3:
            return "dyn";
        case 4:
            return "core";
        default:
            return hex_u16(t);
    }
}

std::string macho_cpu_name(std::uint32_t cpu) {
    switch (cpu) {
        case 7:
            return "i386";
        case 0x01000007:
            return "x86_64";
        case 12:
            return "arm";
        case 0x0100000c:
            return "arm64";
        case 18:
            return "ppc";
        case 0x01000012:
            return "ppc64";
        default:
            return hex_u32(cpu);
    }
}

std::string macho_filetype_name(std::uint32_t ft) {
    switch (ft) {
        case 1:
            return "object";
        case 2:
            return "execute";
        case 3:
            return "fvmlib";
        case 4:
            return "core";
        case 5:
            return "preload";
        case 6:
            return "dylib";
        case 7:
            return "dylinker";
        case 8:
            return "bundle";
        case 9:
            return "dylib_stub";
        case 10:
            return "dsym";
        case 11:
            return "kext";
        case 12:
            return "fileset";
        default:
            return hex_u32(ft);
    }
}

bool magic4(std::span<const unsigned char> b, unsigned char a, unsigned char c, unsigned char d, unsigned char e) {
    return b.size() >= 4 && b[0] == a && b[1] == c && b[2] == d && b[3] == e;
}

std::optional<output::MachoDetail> try_macho_from_prefix(std::span<const unsigned char> b) {
    if (b.size() < 4) {
        return std::nullopt;
    }

    bool fat = false;
    bool little = false;
    bool bits64 = false;
    if (magic4(b, 0xce, 0xfa, 0xed, 0xfe)) {
        little = true;
        bits64 = false;
    } else if (magic4(b, 0xfe, 0xed, 0xfa, 0xce)) {
        little = false;
        bits64 = false;
    } else if (magic4(b, 0xcf, 0xfa, 0xed, 0xfe)) {
        little = true;
        bits64 = true;
    } else if (magic4(b, 0xfe, 0xed, 0xfa, 0xcf)) {
        little = false;
        bits64 = true;
    } else if (magic4(b, 0xca, 0xfe, 0xba, 0xbe)) {
        fat = true;
        little = false;
        bits64 = false;
    } else if (magic4(b, 0xbe, 0xba, 0xfe, 0xca)) {
        fat = true;
        little = true;
        bits64 = false;
    } else if (magic4(b, 0xca, 0xfe, 0xba, 0xbf)) {
        fat = true;
        little = false;
        bits64 = true;
    } else if (magic4(b, 0xbf, 0xba, 0xfe, 0xca)) {
        fat = true;
        little = true;
        bits64 = true;
    } else {
        return std::nullopt;
    }

    output::MachoDetail m;
    m.fat = fat;
    m.bits = bits64 ? "64" : "32";
    m.endian = little ? "le" : "be";

    if (fat) {
        if (b.size() < 8) {
            return std::nullopt;
        }
        const std::uint32_t nfat = little ? le32(b, 4) : be32(b, 4);
        if (nfat > 32) {
            return std::nullopt;
        }
        m.nfat_arch = nfat;
        return m;
    }

    if (b.size() >= 16) {
        const std::uint32_t cpu = little ? le32(b, 4) : be32(b, 4);
        const std::uint32_t ft = little ? le32(b, 12) : be32(b, 12);
        m.cpu = macho_cpu_name(cpu);
        m.filetype = macho_filetype_name(ft);
    }
    return m;
}

bool is_utf8_continuation(unsigned char c) {
    return (c & 0xc0) == 0x80;
}

bool looks_like_utf8_text(std::span<const unsigned char> b) {
    if (b.empty()) {
        return false;
    }
    std::size_t i = 0;
    while (i < b.size()) {
        const unsigned char c = b[i];
        if (c == 0) {
            return false;
        }
        if (c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c < 0x7f)) {
            ++i;
            continue;
        }
        if (c < 0x20) {
            return false;
        }
        int need = 0;
        if ((c & 0xe0) == 0xc0) {
            need = 1;
        } else if ((c & 0xf0) == 0xe0) {
            need = 2;
        } else if ((c & 0xf8) == 0xf0) {
            need = 3;
        } else {
            return false;
        }
        if (i + 1 + static_cast<std::size_t>(need) > b.size()) {
            // 截断的多字节序列：前缀仍可当文本
            break;
        }
        for (int n = 1; n <= need; ++n) {
            if (!is_utf8_continuation(b[i + static_cast<std::size_t>(n)])) {
                return false;
            }
        }
        i += 1 + static_cast<std::size_t>(need);
    }
    return true;
}

std::string utf8_preview(std::span<const unsigned char> b) {
    std::size_t start = 0;
    if (b.size() >= 3 && b[0] == 0xef && b[1] == 0xbb && b[2] == 0xbf) {
        start = 3;
    }
    std::string out;
    std::size_t chars = 0;
    for (std::size_t i = start; i < b.size() && chars < 80;) {
        const unsigned char c = b[i];
        if (c == '\n') {
            break;
        }
        if (c == '\r') {
            break;
        }
        int need = 1;
        if ((c & 0x80) == 0) {
            need = 1;
        } else if ((c & 0xe0) == 0xc0) {
            need = 2;
        } else if ((c & 0xf0) == 0xe0) {
            need = 3;
        } else if ((c & 0xf8) == 0xf0) {
            need = 4;
        } else {
            break;
        }
        if (i + static_cast<std::size_t>(need) > b.size()) {
            break;
        }
        out.append(reinterpret_cast<const char*>(b.data() + i), static_cast<std::size_t>(need));
        i += static_cast<std::size_t>(need);
        ++chars;
    }
    return out;
}

std::string utf16_preview(std::span<const unsigned char> b, bool little) {
    std::size_t i = 2;  // skip BOM
    std::string out;
    std::size_t chars = 0;
    while (i + 1 < b.size() && chars < 80) {
        const std::uint16_t cu =
            little ? static_cast<std::uint16_t>(b[i] | (static_cast<unsigned>(b[i + 1]) << 8))
                   : static_cast<std::uint16_t>((static_cast<unsigned>(b[i]) << 8) | b[i + 1]);
        i += 2;
        if (cu == 0) {
            break;
        }
        if (cu == '\n' || cu == '\r') {
            break;
        }
        if (cu < 0x80) {
            out.push_back(static_cast<char>(cu));
        } else if (cu < 0x800) {
            out.push_back(static_cast<char>(0xc0 | (cu >> 6)));
            out.push_back(static_cast<char>(0x80 | (cu & 0x3f)));
        } else if (cu >= 0xd800 && cu <= 0xdfff) {
            // 代理对：v0.1 预览跳过
            continue;
        } else {
            out.push_back(static_cast<char>(0xe0 | (cu >> 12)));
            out.push_back(static_cast<char>(0x80 | ((cu >> 6) & 0x3f)));
            out.push_back(static_cast<char>(0x80 | (cu & 0x3f)));
        }
        ++chars;
    }
    return out;
}

std::size_t skip_ws_after_optional_utf8_bom(std::span<const unsigned char> b) {
    std::size_t i = 0;
    if (b.size() >= 3 && b[0] == 0xef && b[1] == 0xbb && b[2] == 0xbf) {
        i = 3;
    }
    while (i < b.size()) {
        const unsigned char c = b[i];
        if (c == ' ' || c == '\t' || c == '\n' || c == '\r') {
            ++i;
            continue;
        }
        break;
    }
    return i;
}

bool try_pe_from_prefix(std::span<const unsigned char> b, output::PeDetail& pe) {
    if (b.size() < 0x40 || b[0] != 'M' || b[1] != 'Z') {
        return false;
    }
    const std::uint32_t lfanew = le32(b, 0x3c);
    if (lfanew < 0x40) {
        return false;
    }
    if (static_cast<std::uint64_t>(lfanew) + 24 + 2 > b.size()) {
        return false;
    }
    if (!(b[lfanew] == 'P' && b[lfanew + 1] == 'E' && b[lfanew + 2] == 0 && b[lfanew + 3] == 0)) {
        return false;
    }
    const auto coff = b.subspan(lfanew + 4);
    const std::uint16_t machine = le16(coff, 0);
    const std::uint16_t opt_size = le16(coff, 16);
    pe.machine = pe_machine_name(machine);
    if (opt_size < 2 || coff.size() < 20u + 2u) {
        pe.pe_format = "pe32";
        return true;
    }
    const std::uint16_t magic = le16(coff, 20);
    if (magic == 0x20b) {
        pe.pe_format = "pe32+";
    } else {
        pe.pe_format = "pe32";
    }
    if (opt_size >= 0x46 && coff.size() >= 20u + 0x46u) {
        pe.subsystem = static_cast<int>(le16(coff, 20 + 0x44));
    }
    return true;
}

std::optional<output::JpegDetail> sniff_jpeg(std::span<const unsigned char> b) {
    if (b.size() < 3 || b[0] != 0xff || b[1] != 0xd8 || b[2] != 0xff) {
        return std::nullopt;
    }
    output::JpegDetail j;
    std::size_t i = 2;
    while (i + 3 < b.size()) {
        if (b[i] != 0xff) {
            ++i;
            continue;
        }
        while (i < b.size() && b[i] == 0xff) {
            ++i;
        }
        if (i >= b.size()) {
            break;
        }
        const unsigned char marker = b[i++];
        if (marker == 0xd8 || marker == 0xd9 || (marker >= 0xd0 && marker <= 0xd7) || marker == 0x01) {
            continue;
        }
        if (i + 1 >= b.size()) {
            break;
        }
        const std::uint16_t seglen = be16(b, i);
        if (seglen < 2) {
            break;
        }
        const bool sof = marker == 0xc0 || marker == 0xc1 || marker == 0xc2 || marker == 0xc3 || marker == 0xc5 ||
                         marker == 0xc6 || marker == 0xc7 || marker == 0xc9 || marker == 0xca || marker == 0xcb ||
                         marker == 0xcd || marker == 0xce || marker == 0xcf;
        if (sof && i + 7 <= b.size()) {
            j.height = be16(b, i + 3);
            j.width = be16(b, i + 5);
            break;
        }
        if (seglen < 2 || i + seglen > b.size()) {
            break;
        }
        i += seglen;
    }
    return j;
}

std::uint32_t le24(std::span<const unsigned char> b, std::size_t off) {
    return static_cast<std::uint32_t>(b[off]) | (static_cast<std::uint32_t>(b[off + 1]) << 8) |
           (static_cast<std::uint32_t>(b[off + 2]) << 16);
}

bool fourcc_eq(std::span<const unsigned char> b, std::size_t off, std::string_view tag) {
    if (off + tag.size() > b.size()) {
        return false;
    }
    return std::memcmp(b.data() + off, tag.data(), tag.size()) == 0;
}

bool parse_vp8x_dims(std::span<const unsigned char> payload, std::uint32_t& width, std::uint32_t& height) {
    if (payload.size() < 10) {
        return false;
    }
    width = le24(payload, 4) + 1;
    height = le24(payload, 7) + 1;
    return true;
}

bool parse_vp8_dims(std::span<const unsigned char> payload, std::uint32_t& width, std::uint32_t& height) {
    if (payload.size() < 10) {
        return false;
    }
    if ((payload[0] & 0x01) != 0) {
        return false;  // 非 keyframe，无独立宽高
    }
    if (payload[3] != 0x9d || payload[4] != 0x01 || payload[5] != 0x2a) {
        return false;
    }
    width = static_cast<std::uint32_t>(le16(payload, 6) & 0x3fff);
    height = static_cast<std::uint32_t>(le16(payload, 8) & 0x3fff);
    return width > 0 && height > 0;
}

bool parse_vp8l_dims(std::span<const unsigned char> payload, std::uint32_t& width, std::uint32_t& height) {
    if (payload.size() < 5) {
        return false;
    }
    if (payload[0] != 0x2f) {
        return false;
    }
    const std::uint32_t bits = le32(payload, 1);
    width = (bits & 0x3fffu) + 1;
    height = ((bits >> 14) & 0x3fffu) + 1;
    return true;
}

std::optional<output::WebpDetail> try_webp_from_prefix(std::span<const unsigned char> b) {
    if (b.size() < 12) {
        return std::nullopt;
    }
    if (!fourcc_eq(b, 0, "RIFF") || !fourcc_eq(b, 8, "WEBP")) {
        return std::nullopt;
    }

    output::WebpDetail w;
    std::size_t i = 12;
    while (i + 8 <= b.size()) {
        const std::uint32_t sz = le32(b, i + 4);
        const std::uint64_t payload_off = static_cast<std::uint64_t>(i) + 8;
        const std::uint64_t payload_end = payload_off + sz;
        if (payload_end > b.size()) {
            break;
        }
        const auto payload = b.subspan(static_cast<std::size_t>(payload_off), sz);
        std::uint32_t width = 0;
        std::uint32_t height = 0;
        bool got = false;
        if (fourcc_eq(b, i, "VP8X")) {
            got = parse_vp8x_dims(payload, width, height);
        } else if (fourcc_eq(b, i, "VP8 ")) {
            got = parse_vp8_dims(payload, width, height);
        } else if (fourcc_eq(b, i, "VP8L")) {
            got = parse_vp8l_dims(payload, width, height);
        }
        if (got) {
            w.width = width;
            w.height = height;
            break;
        }
        std::uint64_t next = payload_end;
        if ((sz % 2u) != 0) {
            ++next;
        }
        if (next > b.size()) {
            break;
        }
        i = static_cast<std::size_t>(next);
    }
    return w;
}

bool supported_bmp_dib_size(std::uint32_t size) {
    return size == 12 || size == 40 || size == 52 || size == 56 || size == 108 || size == 124;
}

std::optional<output::BmpDetail> try_bmp_from_prefix(std::span<const unsigned char> b) {
    if (b.size() < 26 || b[0] != 'B' || b[1] != 'M') {
        return std::nullopt;
    }
    const std::uint32_t dib_size = le32(b, 14);
    if (!supported_bmp_dib_size(dib_size)) {
        return std::nullopt;
    }

    output::BmpDetail bmp;
    if (dib_size == 12) {
        if (b.size() >= 22) {
            bmp.width = le16(b, 18);
            bmp.height = le16(b, 20);
        }
        if (b.size() >= 26) {
            bmp.bits_per_pixel = le16(b, 24);
        }
    } else {
        if (b.size() >= 26) {
            bmp.width = static_cast<std::int64_t>(le_i32(b, 18));
            const auto signed_height = static_cast<std::int64_t>(le_i32(b, 22));
            bmp.height = static_cast<std::uint64_t>(signed_height < 0 ? -signed_height : signed_height);
        }
        if (b.size() >= 30) {
            bmp.bits_per_pixel = le16(b, 28);
        }
    }
    return bmp;
}

std::optional<output::TiffDetail> try_tiff_from_prefix(std::span<const unsigned char> b) {
    if (starts_with_bytes(b, {0x49, 0x49, 0x2a, 0x00})) {
        return output::TiffDetail{"little", false};
    }
    if (starts_with_bytes(b, {0x4d, 0x4d, 0x00, 0x2a})) {
        return output::TiffDetail{"big", false};
    }
    if (starts_with_bytes(b, {0x49, 0x49, 0x2b, 0x00})) {
        return output::TiffDetail{"little", true};
    }
    if (starts_with_bytes(b, {0x4d, 0x4d, 0x00, 0x2b})) {
        return output::TiffDetail{"big", true};
    }
    return std::nullopt;
}

std::string format_mtime(const std::filesystem::path& path) {
    std::error_code ec;
    const auto ft = std::filesystem::last_write_time(path, ec);
    if (ec) {
        return {};
    }
    const auto sys = std::chrono::clock_cast<std::chrono::system_clock>(ft);
    const auto secs = std::chrono::time_point_cast<std::chrono::seconds>(sys);
    return std::format("{:%Y-%m-%dT%H:%M:%S}Z", secs);
}

output::FileReport fail_report(std::string_view path, int exit_code, std::string_view code, std::string_view message) {
    output::FileReport r;
    r.path = std::string(path);
    r.ok = false;
    r.exit_code = exit_code;
    r.error = output::ErrorInfo{std::string(code), std::string(message)};
    return r;
}

bool offset_fits_streamoff(std::uint64_t off) {
    return off <= static_cast<std::uint64_t>(std::numeric_limits<std::streamoff>::max());
}

std::optional<std::uint64_t> resolve_stream_size(std::istream& in, std::optional<std::uint64_t> file_size) {
    if (file_size) {
        return file_size;
    }
    in.clear();
    in.seekg(0, std::ios::end);
    const auto pos = in.tellg();
    if (pos < 0) {
        return std::nullopt;
    }
    return static_cast<std::uint64_t>(pos);
}

}  // namespace

output::FileReport sniff_prefix(std::string_view path, std::span<const unsigned char> prefix,
                                std::optional<std::uint64_t> total_size, std::optional<std::string> modified) {
    output::FileReport r;
    r.path = std::string(path);
    r.ok = true;
    r.exit_code = kExitOk;
    r.size = total_size;
    r.modified = std::move(modified);
    r.bytes_read = prefix.size();
    r.magic = to_hex(prefix, 8);

    if (prefix.empty() && (!total_size || *total_size == 0)) {
        r.kind = "empty";
        r.magic = "";
        return r;
    }

    output::PeDetail pe{};
    if (try_pe_from_prefix(prefix, pe)) {
        r.kind = "pe";
        r.pe = std::move(pe);
        return r;
    }

    if (prefix.size() >= 4 && prefix[0] == 0x7f && prefix[1] == 'E' && prefix[2] == 'L' && prefix[3] == 'F') {
        output::ElfDetail elf;
        const unsigned char cls = prefix.size() > 4 ? prefix[4] : 0;
        const unsigned char data = prefix.size() > 5 ? prefix[5] : 0;
        elf.elf_class = cls == 2 ? "64" : "32";
        elf.endian = data == 2 ? "be" : "le";
        std::uint16_t type = 0;
        std::uint16_t mach = 0;
        if (prefix.size() >= 20) {
            if (elf.endian == "le") {
                type = le16(prefix, 16);
                mach = le16(prefix, 18);
            } else {
                type = be16(prefix, 16);
                mach = be16(prefix, 18);
            }
        }
        elf.type = elf_type_name(type);
        elf.machine = elf_machine_name(mach);
        r.kind = "elf";
        r.elf = std::move(elf);
        return r;
    }

    if (auto macho = try_macho_from_prefix(prefix)) {
        r.kind = "macho";
        r.macho = std::move(*macho);
        return r;
    }

    // WASM：\0asm + little-endian version，必须 8 字节。
    if (prefix.size() >= 8 && prefix[0] == 0x00 && prefix[1] == 0x61 && prefix[2] == 0x73 && prefix[3] == 0x6d) {
        output::WasmDetail wasm;
        wasm.version = le32(prefix, 4);
        r.kind = "wasm";
        r.wasm = wasm;
        return r;
    }

    static constexpr unsigned char kPng[] = {0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a};
    if (prefix.size() >= 8 && std::equal(std::begin(kPng), std::end(kPng), prefix.begin())) {
        output::PngDetail png;
        if (prefix.size() >= 24 && std::memcmp(prefix.data() + 12, "IHDR", 4) == 0) {
            png.width = be32(prefix, 16);
            png.height = be32(prefix, 20);
            if (prefix.size() >= 26) {
                png.bit_depth = prefix[24];
                png.color_type = prefix[25];
            }
        }
        r.kind = "png";
        r.png = std::move(png);
        return r;
    }

    if (auto jpeg = sniff_jpeg(prefix)) {
        r.kind = "jpeg";
        r.jpeg = std::move(*jpeg);
        return r;
    }

    if (starts_with(prefix, "GIF87a") || starts_with(prefix, "GIF89a")) {
        output::GifDetail gif;
        gif.version = starts_with(prefix, "GIF89a") ? "89a" : "87a";
        if (prefix.size() >= 10) {
            gif.width = le16(prefix, 6);
            gif.height = le16(prefix, 8);
        }
        r.kind = "gif";
        r.gif = std::move(gif);
        return r;
    }

    if (auto webp = try_webp_from_prefix(prefix)) {
        r.kind = "webp";
        r.webp = std::move(*webp);
        return r;
    }

    if (auto bmp = try_bmp_from_prefix(prefix)) {
        r.kind = "bmp";
        r.bmp = std::move(*bmp);
        return r;
    }

    if (auto tiff = try_tiff_from_prefix(prefix)) {
        r.kind = "tiff";
        r.tiff = std::move(*tiff);
        return r;
    }

    if (starts_with_bytes(prefix, {0x50, 0x4b, 0x03, 0x04}) || starts_with_bytes(prefix, {0x50, 0x4b, 0x05, 0x06}) ||
        starts_with_bytes(prefix, {0x50, 0x4b, 0x07, 0x08})) {
        output::ZipDetail zip;
        zip.local = starts_with_bytes(prefix, {0x50, 0x4b, 0x03, 0x04});
        r.kind = "zip";
        r.zip = zip;
        return r;
    }

    if (starts_with(prefix, "%PDF-")) {
        output::PdfDetail pdf;
        std::size_t i = 5;
        while (i < prefix.size() && i < 13) {
            const unsigned char c = prefix[i];
            if (c == 0 || c == ' ' || c == '\t' || c == '\r' || c == '\n' || c == '%') {
                break;
            }
            pdf.pdf_version.push_back(static_cast<char>(c));
            ++i;
        }
        r.kind = "pdf";
        r.pdf = std::move(pdf);
        return r;
    }

    const std::size_t json_i = skip_ws_after_optional_utf8_bom(prefix);
    if (json_i < prefix.size() && (prefix[json_i] == '{' || prefix[json_i] == '[')) {
        output::JsonDetail js;
        js.top_level = prefix[json_i] == '{' ? "object" : "array";
        r.kind = "json";
        r.json = std::move(js);
        return r;
    }

    if (prefix.size() >= 2 && prefix[0] == 0xff && prefix[1] == 0xfe) {
        output::TextDetail t;
        t.encoding = "utf-16le";
        t.preview = utf16_preview(prefix, true);
        r.kind = "text";
        r.text = std::move(t);
        return r;
    }
    if (prefix.size() >= 2 && prefix[0] == 0xfe && prefix[1] == 0xff) {
        output::TextDetail t;
        t.encoding = "utf-16be";
        t.preview = utf16_preview(prefix, false);
        r.kind = "text";
        r.text = std::move(t);
        return r;
    }
    if (looks_like_utf8_text(prefix) ||
        (prefix.size() >= 3 && prefix[0] == 0xef && prefix[1] == 0xbb && prefix[2] == 0xbf)) {
        output::TextDetail t;
        const bool bom = prefix.size() >= 3 && prefix[0] == 0xef && prefix[1] == 0xbb && prefix[2] == 0xbf;
        t.encoding = bom ? "utf-8-bom" : "utf-8";
        t.preview = utf8_preview(prefix);
        r.kind = "text";
        r.text = std::move(t);
        return r;
    }

    r.kind = "unknown";
    return r;
}

void attach_zip_entries(output::FileReport& report, std::istream& in, std::span<const unsigned char> prefix,
                        std::optional<std::uint64_t> file_size, bool can_seek) {
    if (!report.kind || *report.kind != "zip" || !report.zip) {
        return;
    }
    ZipEntryList listed;
    if (file_size && *file_size <= prefix.size()) {
        listed = list_zip_central_directory(prefix);
    } else if (can_seek) {
        std::uint64_t sz = file_size.value_or(0);
        if (!file_size) {
            in.clear();
            in.seekg(0, std::ios::end);
            const auto pos = in.tellg();
            if (pos >= 0) {
                sz = static_cast<std::uint64_t>(pos);
            }
        }
        listed = list_zip_central_directory(in, sz);
    } else {
        listed = list_zip_central_directory(prefix);
    }
    report.zip->entries = std::move(listed.names);
    if (listed.extra_bytes_read > 0 && report.bytes_read) {
        *report.bytes_read += listed.extra_bytes_read;
    }
}

void attach_png_chunks(output::FileReport& report, std::istream& in, std::span<const unsigned char> prefix,
                       std::optional<std::uint64_t> file_size, bool can_seek) {
    if (!report.kind || *report.kind != "png" || !report.png) {
        return;
    }
    PngChunkList listed;
    if (file_size && *file_size <= prefix.size()) {
        listed = list_png_chunks(prefix);
    } else if (can_seek) {
        std::uint64_t sz = file_size.value_or(0);
        if (!file_size) {
            in.clear();
            in.seekg(0, std::ios::end);
            const auto pos = in.tellg();
            if (pos >= 0) {
                sz = static_cast<std::uint64_t>(pos);
            }
        }
        listed = list_png_chunks(in, sz, prefix.size());
    } else {
        listed = list_png_chunks(prefix);
    }
    report.png->chunks = std::move(listed.chunks);
    if (listed.extra_bytes_read > 0 && report.bytes_read) {
        *report.bytes_read += listed.extra_bytes_read;
    }
}

void attach_pe_deep(output::FileReport& report, std::istream& in, std::span<const unsigned char> prefix,
                    std::optional<std::uint64_t> file_size, bool can_seek) {
    if (!report.kind || *report.kind != "pe" || !report.pe) {
        return;
    }
    PeDeepList listed;
    if (can_seek) {
        std::uint64_t sz = file_size.value_or(0);
        if (!file_size) {
            in.clear();
            in.seekg(0, std::ios::end);
            const auto pos = in.tellg();
            if (pos >= 0) {
                sz = static_cast<std::uint64_t>(pos);
            }
        }
        listed = list_pe_deep(in, sz, report.bytes_read.value_or(prefix.size()));
    } else {
        listed = list_pe_deep(prefix);
    }
    report.pe->sections = std::move(listed.sections);
    report.pe->imports = std::move(listed.imports);
    if (listed.extra_bytes_read > 0 && report.bytes_read) {
        *report.bytes_read += listed.extra_bytes_read;
    }
}

void attach_pe_links(output::FileReport& report, std::istream& in, std::span<const unsigned char> prefix,
                     std::optional<std::uint64_t> file_size, bool can_seek, bool want_links) {
    if (!want_links || !report.pe || !report.kind || *report.kind != "pe") {
        return;
    }
    PeLinksList listed;
    if (can_seek) {
        if (const auto size = resolve_stream_size(in, file_size)) {
            listed = list_pe_links(in, prefix, *size);
        }
    } else {
        listed = list_pe_links(prefix);
    }
    report.pe->delay_imports = std::move(listed.delay_imports);
    report.pe->exports = std::move(listed.exports);
    if (report.bytes_read) {
        *report.bytes_read += listed.extra_bytes_read;
    }
}

void attach_wasm_sections(output::FileReport& report, std::istream& in, std::span<const unsigned char> prefix,
                          std::optional<std::uint64_t> file_size, bool can_seek, bool custom_names) {
    if (!report.kind || *report.kind != "wasm" || !report.wasm) {
        return;
    }
    if (report.wasm->version != 1) {
        report.wasm->sections = std::vector<output::WasmSection>{};
        return;
    }
    WasmSectionList listed;
    if (file_size && *file_size <= prefix.size()) {
        listed = list_wasm_sections(prefix, custom_names);
    } else if (can_seek) {
        std::uint64_t sz = file_size.value_or(0);
        if (!file_size) {
            in.clear();
            in.seekg(0, std::ios::end);
            const auto end = in.tellg();
            if (end >= 0) {
                sz = static_cast<std::uint64_t>(end);
            }
        }
        listed = list_wasm_sections(in, sz, prefix.size(), custom_names);
    } else {
        listed = list_wasm_sections(prefix, custom_names);
    }
    report.wasm->sections = std::move(listed.sections);
    if (listed.extra_bytes_read > 0 && report.bytes_read) {
        *report.bytes_read += listed.extra_bytes_read;
    }
}

void attach_macho_load_commands(output::FileReport& report, std::istream& in, std::span<const unsigned char> prefix,
                                std::optional<std::uint64_t> file_size, bool can_seek, bool want_commands,
                                bool want_links) {
    if (!report.kind || *report.kind != "macho" || !report.macho) {
        return;
    }
    if (report.macho->fat) {
        if (want_commands) {
            report.macho->load_commands = std::vector<output::MachoLoadCommand>{};
        }
        if (want_links) {
            report.macho->links = std::vector<output::MachoLink>{};
        }
        return;
    }
    MachoLoadCommandList listed;
    if (file_size && *file_size <= prefix.size()) {
        listed = list_macho_load_commands(prefix, want_links);
    } else if (can_seek) {
        std::uint64_t sz = file_size.value_or(0);
        if (!file_size) {
            in.clear();
            in.seekg(0, std::ios::end);
            const auto end = in.tellg();
            if (end >= 0) {
                sz = static_cast<std::uint64_t>(end);
            }
        }
        listed = list_macho_load_commands(in, prefix, sz, prefix.size(), want_links);
    } else {
        listed = list_macho_load_commands(prefix, want_links);
    }
    if (want_commands) {
        report.macho->load_commands = std::move(listed.commands);
    }
    if (want_links) {
        report.macho->links = std::move(listed.links);
    }
    if (listed.extra_bytes_read > 0 && report.bytes_read) {
        *report.bytes_read += listed.extra_bytes_read;
    }
}

// 只编码调用方已经持有的原始前缀。不读取、不 seek，也不改 bytes_read。
void attach_hex_prefix(output::FileReport& report, std::span<const unsigned char> original, const InspectFlags& flags) {
    if (!flags.hex_bytes || !report.ok) {
        return;
    }
    const auto n = std::min<std::size_t>(*flags.hex_bytes, original.size());
    report.hex = to_hex(original.first(n), n);
}

void attach_optional_lists(output::FileReport& report, std::istream& in, std::span<const unsigned char> prefix,
                           std::optional<std::uint64_t> file_size, bool can_seek, InspectFlags flags) {
    if (flags.list_zip_entries) {
        attach_zip_entries(report, in, prefix, file_size, can_seek);
    }
    if (flags.list_png_chunks) {
        attach_png_chunks(report, in, prefix, file_size, can_seek);
    }
    if (flags.list_pe_deep) {
        attach_pe_deep(report, in, prefix, file_size, can_seek);
    }
    if (flags.list_wasm_sections) {
        attach_wasm_sections(report, in, prefix, file_size, can_seek, flags.wasm_custom_names);
    }
    if (flags.list_macho_load_commands || flags.list_macho_links) {
        attach_macho_load_commands(report, in, prefix, file_size, can_seek, flags.list_macho_load_commands,
                                   flags.list_macho_links);
    }
}

output::FileReport inspect_stream(std::istream& in, std::string_view path, std::optional<std::uint64_t> file_size,
                                  std::optional<std::string> modified, bool can_seek, InspectFlags flags) {
    if (file_size && *file_size == 0) {
        auto report = sniff_prefix(path, {}, file_size, std::move(modified));
        attach_hex_prefix(report, {}, flags);
        return report;
    }

    std::vector<unsigned char> buf(kPrefixLimit);
    in.read(reinterpret_cast<char*>(buf.data()), static_cast<std::streamsize>(buf.size()));
    if (in.bad()) {
        return fail_report(path, kExitNo, "io_error", "读取失败：" + std::string(path));
    }
    buf.resize(static_cast<std::size_t>(in.gcount()));

    if (buf.empty()) {
        // 保留调用方给出的大小。stdin 的 file_size 是 nullopt，不能改成 0；
        // 已知大小为 0 的普通文件已在上方返回。
        auto report = sniff_prefix(path, {}, file_size, std::move(modified));
        attach_hex_prefix(report, {}, flags);
        return report;
    }

    // 可 seek 且 MZ：e_lfanew 超出已读窗口时，先校验文件大小与 streamoff，再 seek 读取 PE 头。
    // 禁止按 e_lfanew 分配中间空洞——畸形小文件的 UINT32_MAX 偏移会变成数 GiB 申请。
    if (can_seek && buf.size() >= 0x40 && buf[0] == 'M' && buf[1] == 'Z') {
        constexpr std::size_t kPeHeaderSize = 4 + 20 + 0x46;  // PE sig + COFF + 到 subsystem 的可选头
        constexpr std::size_t kPeMinBytes = 4 + 20 + 2;       // 签名 + COFF + Optional Magic
        const std::uint32_t lfanew = le32(std::span<const unsigned char>(buf.data(), buf.size()), 0x3c);
        const auto lfanew64 = static_cast<std::uint64_t>(lfanew);
        const std::uint64_t need = lfanew64 + kPeHeaderSize;
        if (lfanew >= 0x40 && need > buf.size()) {
            const auto file_sz = resolve_stream_size(in, file_size);
            if (file_sz && offset_fits_streamoff(lfanew64) && lfanew64 < *file_sz) {
                const auto remain = *file_sz - lfanew64;
                const auto want = static_cast<std::size_t>(std::min<std::uint64_t>(kPeHeaderSize, remain));
                unsigned char hdr[kPeHeaderSize]{};
                in.clear();
                in.seekg(static_cast<std::streamoff>(lfanew64), std::ios::beg);
                if (in) {
                    in.read(reinterpret_cast<char*>(hdr), static_cast<std::streamsize>(want));
                    const auto got = static_cast<std::size_t>(in.gcount());
                    if (got >= kPeMinBytes && hdr[0] == 'P' && hdr[1] == 'E' && hdr[2] == 0 && hdr[3] == 0) {
                        // 只拼接 DOS 头与刚读到的 PE 头，把 e_lfanew 改写到紧凑缓冲内。
                        std::vector<unsigned char> compact(0x40 + got);
                        std::memcpy(compact.data(), buf.data(), 0x40);
                        compact[0x3c] = 0x40;
                        compact[0x3d] = 0;
                        compact[0x3e] = 0;
                        compact[0x3f] = 0;
                        std::memcpy(compact.data() + 0x40, hdr, got);
                        auto report = sniff_prefix(path, compact, file_size, modified);
                        if (report.kind && *report.kind == "pe") {
                            report.bytes_read = static_cast<std::uint64_t>(buf.size()) + static_cast<std::uint64_t>(got);
                            attach_optional_lists(report, in, compact, file_size, can_seek, flags);
                            attach_pe_links(report, in, buf, file_size, can_seek, flags.list_pe_links);
                            // hex 用 seek 之前的原始缓冲，不用改写 e_lfanew 后的 compact。
                            attach_hex_prefix(report, buf, flags);
                            return report;
                        }
                    }
                }
            }
        }
    }

    auto report = sniff_prefix(path, buf, file_size, std::move(modified));
    attach_optional_lists(report, in, buf, file_size, can_seek, flags);
    attach_pe_links(report, in, buf, file_size, can_seek, flags.list_pe_links);
    attach_hex_prefix(report, buf, flags);
    return report;
}

output::FileReport inspect_path_file(std::string_view utf8_path, InspectFlags flags) {
    const auto info = inspect_path(utf8_path);
    if (info.kind == PathKind::Empty || info.kind == PathKind::NotRegular) {
        return fail_report(utf8_path, kExitInvalid, "invalid_input", info.message);
    }
    if (info.kind == PathKind::Directory) {
        return fail_report(utf8_path, kExitInvalid, "is_directory", info.message);
    }
    if (info.kind == PathKind::Missing) {
        return fail_report(utf8_path, kExitNotFound, "not_found", info.message);
    }
    if (info.kind == PathKind::Permission) {
        return fail_report(utf8_path, kExitPermission, "permission_denied", info.message);
    }

    // 打开前再确认跟随目标仍是普通文件。FIFO 上 file_size 会失败，失败后不得继续 ifstream。
    {
        std::error_code type_ec;
        const auto followed = std::filesystem::status(info.native, type_ec);
        if (!type_ec && !std::filesystem::is_regular_file(followed)) {
            if (std::filesystem::is_directory(followed)) {
                return fail_report(utf8_path, kExitInvalid, "is_directory",
                                   "是目录，headx 不递归：" + std::string(utf8_path));
            }
            return fail_report(utf8_path, kExitInvalid, "invalid_input",
                               "不是普通文件：" + std::string(utf8_path));
        }
    }

    std::error_code ec;
    const auto sz = std::filesystem::file_size(info.native, ec);
    std::optional<std::uint64_t> file_size;
    if (!ec) {
        file_size = sz;
    }
    std::optional<std::string> modified;
    auto mt = format_mtime(info.native);
    if (!mt.empty()) {
        modified = std::move(mt);
    }

    std::ifstream in;
#ifdef _WIN32
    in.open(info.native.wstring(), std::ios::binary);
#else
    in.open(info.native, std::ios::binary);
#endif
    if (!in) {
        return fail_report(utf8_path, kExitPermission, "permission_denied", "无法打开：" + std::string(utf8_path));
    }
    return inspect_stream(in, utf8_path, file_size, std::move(modified), true, flags);
}

}  // namespace headx::core
