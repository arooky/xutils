#include "pe_deep.hpp"

#include <algorithm>
#include <cstring>
#include <limits>
#include <optional>
#include <string_view>
#include <utility>
#include <vector>

namespace headx::core {
namespace {

constexpr std::size_t kCoffSize = 20;
constexpr std::size_t kSectionSize = 40;
constexpr std::size_t kImportDescSize = 20;
constexpr std::size_t kMaxDllName = 260;

std::uint16_t le16(const unsigned char* p) {
    return static_cast<std::uint16_t>(p[0] | (static_cast<unsigned>(p[1]) << 8));
}

std::uint32_t le32(const unsigned char* p) {
    return static_cast<std::uint32_t>(p[0] | (static_cast<unsigned>(p[1]) << 8) |
                                      (static_cast<unsigned>(p[2]) << 16) |
                                      (static_cast<unsigned>(p[3]) << 24));
}

bool read_at(std::istream& in, std::uint64_t off, unsigned char* dst, std::size_t n) {
    if (n == 0) {
        return true;
    }
    if (off > static_cast<std::uint64_t>(std::numeric_limits<std::streamoff>::max())) {
        return false;
    }
    in.clear();
    in.seekg(static_cast<std::streamoff>(off), std::ios::beg);
    if (!in) {
        return false;
    }
    in.read(reinterpret_cast<char*>(dst), static_cast<std::streamsize>(n));
    return in && static_cast<std::size_t>(in.gcount()) == n;
}

void account(PeDeepList& out, std::uint64_t off, std::size_t n, std::uint64_t already_read) {
    const std::uint64_t end = off + n;
    if (end <= already_read) {
        return;
    }
    if (off >= already_read) {
        out.extra_bytes_read += n;
    } else {
        out.extra_bytes_read += end - already_read;
    }
}

std::string section_name(const unsigned char* raw8) {
    std::size_t n = 8;
    while (n > 0 && raw8[n - 1] == 0) {
        --n;
    }
    return std::string(reinterpret_cast<const char*>(raw8), n);
}

bool desc_is_null(const unsigned char* d) {
    for (std::size_t i = 0; i < kImportDescSize; ++i) {
        if (d[i] != 0) {
            return false;
        }
    }
    return true;
}

struct SectionRaw {
    output::PeSection listed;
    std::uint32_t virtual_address = 0;
    std::uint32_t pointer_to_raw = 0;
    std::uint32_t virtual_size = 0;
    std::uint32_t raw_size = 0;
};

std::optional<std::uint64_t> rva_to_off(const std::vector<SectionRaw>& secs, std::uint32_t rva) {
    const auto rva64 = static_cast<std::uint64_t>(rva);
    for (const auto& s : secs) {
        const auto span = static_cast<std::uint64_t>(std::max(s.virtual_size, s.raw_size));
        if (span == 0) {
            continue;
        }
        const auto va = static_cast<std::uint64_t>(s.virtual_address);
        // 区间上界用 64 位：virtual_address + span 在 uint32 上会回绕，把高位 RVA 判出区间。
        if (rva64 >= va && rva64 - va < span) {
            return static_cast<std::uint64_t>(s.pointer_to_raw) + (rva64 - va);
        }
    }
    return std::nullopt;
}

template <typename ReadN>
PeDeepList parse(ReadN&& read_n, std::uint64_t file_size, std::uint64_t already_read) {
    PeDeepList out;
    if (file_size < 0x40) {
        return out;
    }
    unsigned char dos[0x40];
    if (!read_n(0, dos, 0x40)) {
        return out;
    }
    account(out, 0, 0x40, already_read);
    if (dos[0] != 'M' || dos[1] != 'Z') {
        return out;
    }
    const std::uint32_t lfanew = le32(dos + 0x3c);
    if (lfanew < 0x40) {
        return out;
    }
    const std::uint64_t sig_off = lfanew;
    if (sig_off > file_size || file_size - sig_off < 4 + kCoffSize) {
        return out;
    }
    unsigned char sig_coff[4 + kCoffSize];
    if (!read_n(sig_off, sig_coff, sizeof(sig_coff))) {
        return out;
    }
    account(out, sig_off, sizeof(sig_coff), already_read);
    if (!(sig_coff[0] == 'P' && sig_coff[1] == 'E' && sig_coff[2] == 0 && sig_coff[3] == 0)) {
        return out;
    }
    const unsigned char* coff = sig_coff + 4;
    const std::uint16_t nsec = le16(coff + 2);
    const std::uint16_t opt_size = le16(coff + 16);
    const std::uint64_t opt_off = sig_off + 4 + kCoffSize;
    if (opt_size < 2 || opt_off > file_size || file_size - opt_off < opt_size) {
        return out;
    }

    std::vector<unsigned char> opt(opt_size);
    if (!read_n(opt_off, opt.data(), opt_size)) {
        return out;
    }
    account(out, opt_off, opt_size, already_read);

    const std::uint64_t sect_off = opt_off + opt_size;
    const std::uint16_t nsec_use = static_cast<std::uint16_t>(std::min<std::size_t>(nsec, kMaxPeSections));
    std::vector<SectionRaw> secs;
    secs.reserve(nsec_use);
    for (std::uint16_t i = 0; i < nsec_use; ++i) {
        const std::uint64_t off = sect_off + static_cast<std::uint64_t>(i) * kSectionSize;
        if (off > file_size || file_size - off < kSectionSize) {
            break;
        }
        unsigned char sh[kSectionSize];
        if (!read_n(off, sh, kSectionSize)) {
            break;
        }
        account(out, off, kSectionSize, already_read);
        SectionRaw s;
        s.listed.name = section_name(sh);
        s.listed.virtual_size = le32(sh + 8);
        s.listed.raw_size = le32(sh + 16);
        s.virtual_size = s.listed.virtual_size;
        s.virtual_address = le32(sh + 12);
        s.raw_size = s.listed.raw_size;
        s.pointer_to_raw = le32(sh + 20);
        out.sections.push_back(s.listed);
        secs.push_back(s);
    }

    const std::uint16_t magic = le16(opt.data());
    std::size_t dd_off = 0;
    if (magic == 0x10b) {
        dd_off = 96;
    } else if (magic == 0x20b) {
        dd_off = 112;
    } else {
        return out;
    }
    if (opt_size < dd_off + 4) {
        return out;
    }
    const std::uint32_t n_rva = le32(opt.data() + (magic == 0x10b ? 92 : 108));
    if (n_rva < 2 || opt_size < dd_off + 16) {
        return out;
    }
    const std::uint32_t import_rva = le32(opt.data() + dd_off + 8);
    const std::uint32_t import_size = le32(opt.data() + dd_off + 12);
    if (import_rva == 0 || import_size < kImportDescSize) {
        return out;
    }
    const auto import_off = rva_to_off(secs, import_rva);
    if (!import_off) {
        return out;
    }

    const std::size_t max_desc = static_cast<std::size_t>(import_size / kImportDescSize);
    for (std::size_t i = 0; i < max_desc && out.imports.size() < kMaxPeImports; ++i) {
        const std::uint64_t off = *import_off + i * kImportDescSize;
        if (off > file_size || file_size - off < kImportDescSize) {
            break;
        }
        unsigned char desc[kImportDescSize];
        if (!read_n(off, desc, kImportDescSize)) {
            break;
        }
        account(out, off, kImportDescSize, already_read);
        if (desc_is_null(desc)) {
            break;
        }
        const std::uint32_t name_rva = le32(desc + 12);
        if (name_rva == 0) {
            break;
        }
        const auto name_off = rva_to_off(secs, name_rva);
        if (!name_off) {
            continue;
        }
        unsigned char namebuf[kMaxDllName + 1];
        std::size_t got = 0;
        const std::uint64_t noff = *name_off;
        if (noff >= file_size) {
            continue;
        }
        const std::size_t want = static_cast<std::size_t>(
            std::min<std::uint64_t>(kMaxDllName, file_size - noff));
        if (!read_n(noff, namebuf, want)) {
            continue;
        }
        account(out, noff, want, already_read);
        namebuf[want] = 0;
        while (got < want && namebuf[got] != 0) {
            ++got;
        }
        if (got == 0) {
            continue;
        }
        out.imports.emplace_back(reinterpret_cast<const char*>(namebuf), got);
    }
    return out;
}

bool valid_link_utf8(std::string_view s) {
    std::size_t i = 0;
    while (i < s.size()) {
        const auto c = static_cast<unsigned char>(s[i++]);
        if (c < 0x80) {
            continue;
        }
        unsigned need = 0;
        unsigned lo = 0x80;
        unsigned hi = 0xbf;
        if (c >= 0xc2 && c <= 0xdf) {
            need = 1;
        } else if (c >= 0xe0 && c <= 0xef) {
            need = 2;
            if (c == 0xe0) lo = 0xa0;
            if (c == 0xed) hi = 0x9f;
        } else if (c >= 0xf0 && c <= 0xf4) {
            need = 3;
            if (c == 0xf0) lo = 0x90;
            if (c == 0xf4) hi = 0x8f;
        } else {
            return false;
        }
        if (s.size() - i < need) {
            return false;
        }
        for (unsigned j = 0; j < need; ++j) {
            const auto b = static_cast<unsigned char>(s[i++]);
            if (b < (j == 0 ? lo : 0x80) || b > (j == 0 ? hi : 0xbf)) {
                return false;
            }
        }
    }
    return true;
}

template <typename ReadRaw>
PeLinksList parse_links(ReadRaw&& read_raw, std::uint64_t file_size, std::uint64_t prefix_size) {
    PeLinksList out;
    auto read = [&](std::uint64_t off, unsigned char* dst, std::size_t n) -> std::size_t {
        if (off >= file_size) {
            return 0;
        }
        const auto want = static_cast<std::size_t>(std::min<std::uint64_t>(n, file_size - off));
        const auto got = read_raw(off, dst, want);
        const auto lo = std::max(off, prefix_size);
        if (off + got > lo) {
            out.extra_bytes_read += off + got - lo;
        }
        return got;
    };
    auto u32 = [&](std::uint64_t off) -> std::optional<std::uint32_t> {
        unsigned char b[4]{};
        if (read(off, b, 4) != 4) {
            return std::nullopt;
        }
        return le32(b);
    };
    unsigned char dos[64]{};
    if (read(0, dos, sizeof(dos)) != sizeof(dos) || dos[0] != 'M' || dos[1] != 'Z') {
        return out;
    }
    const std::uint64_t sig_off = le32(dos + 60);
    unsigned char coff[24]{};
    if (sig_off < 64 || read(sig_off, coff, sizeof(coff)) != sizeof(coff) ||
        std::memcmp(coff, "PE\0\0", 4) != 0) {
        return out;
    }
    const auto opt_size = le16(coff + 20);
    const auto opt_off = sig_off + 24;
    unsigned char magic_bytes[2]{};
    if (opt_size < 2 || read(opt_off, magic_bytes, 2) != 2) {
        return out;
    }
    const auto magic = le16(magic_bytes);
    if (magic != 0x10b && magic != 0x20b) {
        return out;
    }
    const std::uint64_t dd = magic == 0x10b ? 96 : 112;
    auto opt_u32 = [&](std::uint64_t off) -> std::optional<std::uint32_t> {
        if (off > opt_size || opt_size - off < 4) {
            return std::nullopt;
        }
        return u32(opt_off + off);
    };
    const auto n_rva = opt_u32(dd - 4);
    if (!n_rva) {
        return out;
    }
    auto directory = [&](std::uint32_t index) -> std::optional<std::pair<std::uint32_t, std::uint32_t>> {
        if (*n_rva <= index) {
            return std::nullopt;
        }
        const auto rva = opt_u32(dd + static_cast<std::uint64_t>(index) * 8);
        const auto size = opt_u32(dd + static_cast<std::uint64_t>(index) * 8 + 4);
        if (!rva || !size || *rva == 0 || *size == 0) {
            return std::nullopt;
        }
        return std::pair{*rva, *size};
    };
    const auto delay = directory(13);
    const auto exports = directory(0);
    if (!delay && !exports) {
        return out;
    }
    if (exports) {
        out.exports.emplace();
    }
    std::vector<SectionRaw> secs;
    const auto count = std::min<std::size_t>(le16(coff + 6), kMaxPeSections);
    for (std::size_t i = 0; i < count; ++i) {
        const auto off = opt_off + opt_size + i * kSectionSize;
        if (off > file_size || file_size - off < kSectionSize) {
            break;
        }
        unsigned char fields[16]{};
        if (read(off + 8, fields, sizeof(fields)) != sizeof(fields)) {
            break;
        }
        SectionRaw s;
        s.virtual_size = le32(fields);
        s.virtual_address = le32(fields + 4);
        s.raw_size = le32(fields + 8);
        s.pointer_to_raw = le32(fields + 12);
        secs.push_back(std::move(s));
    }
    std::uint64_t budget = kPeLinkNameBudget;
    auto name = [&](std::uint32_t rva) -> std::optional<std::string> {
        const auto off = rva == 0 ? std::nullopt : rva_to_off(secs, rva);
        if (!off || budget == 0) {
            return std::nullopt;
        }
        unsigned char b[kMaxPeLinkName + 1]{};
        const auto want = static_cast<std::size_t>(std::min<std::uint64_t>(sizeof(b), budget));
        const auto got = read(*off, b, want);
        budget -= got;
        const auto nul = std::find(b, b + got, 0);
        if (nul == b + got) {
            return std::nullopt;
        }
        std::string text(reinterpret_cast<const char*>(b), static_cast<std::size_t>(nul - b));
        return valid_link_utf8(text) ? std::optional<std::string>(std::move(text)) : std::nullopt;
    };
    if (delay) {
        const auto off = rva_to_off(secs, delay->first);
        if (off) {
            std::optional<std::uint64_t> image_base;
            const auto base_off = magic == 0x10b ? 28u : 24u;
            const auto base_size = magic == 0x10b ? 4u : 8u;
            for (std::size_t i = 0; i < delay->second / 32 && out.delay_imports.size() < kMaxPeImports; ++i) {
                unsigned char desc[32]{};
                if (read(*off + i * 32, desc, sizeof(desc)) != sizeof(desc)) {
                    break;
                }
                const auto dll = le32(desc + 4);
                if (dll == 0 || std::all_of(std::begin(desc), std::end(desc), [](unsigned char c) { return c == 0; })) {
                    break;
                }
                if ((le32(desc) & 1u) != 0) {
                    out.delay_imports.push_back(name(dll));
                } else {
                    if (!image_base && base_off + base_size <= opt_size) {
                        unsigned char base[8]{};
                        if (read(opt_off + base_off, base, base_size) == base_size) {
                            image_base = le32(base);
                            if (base_size == 8) {
                                *image_base |= static_cast<std::uint64_t>(le32(base + 4)) << 32;
                            }
                        }
                    }
                    if (!image_base || dll < *image_base) {
                        out.delay_imports.push_back(std::nullopt);
                    } else {
                        out.delay_imports.push_back(name(static_cast<std::uint32_t>(dll - *image_base)));
                    }
                }
            }
        }
    }
    if (exports) {
        const auto off = rva_to_off(secs, exports->first);
        if (off) {
            unsigned char fields[40]{};
            const auto got = read(*off, fields, std::min<std::size_t>(sizeof(fields), exports->second));
            auto field = [&](std::size_t pos) -> std::optional<std::uint32_t> {
                return pos + 4 <= got ? std::optional<std::uint32_t>(le32(fields + pos)) : std::nullopt;
            };
            auto& e = *out.exports;
            if (const auto rva = field(12)) {
                e.name = name(*rva);
            }
            e.ordinal_base = field(16);
            e.function_count = field(20);
            e.name_count = field(24);
            const auto names_rva = field(32);
            const auto names_off = names_rva && *names_rva != 0 ? rva_to_off(secs, *names_rva) : std::nullopt;
            if (e.name_count && names_off) {
                const auto n = std::min<std::size_t>(*e.name_count, kMaxPeImports);
                for (std::size_t i = 0; i < n; ++i) {
                    const auto rva = u32(*names_off + i * 4);
                    if (!rva) {
                        break;
                    }
                    e.names.push_back(name(*rva));
                }
            }
        }
    }
    return out;
}

}  // namespace

PeDeepList list_pe_deep(std::span<const unsigned char> whole) {
    auto read_n = [&](std::uint64_t off, unsigned char* dst, std::size_t n) {
        if (n == 0) {
            return true;
        }
        if (off > whole.size() || whole.size() - static_cast<std::size_t>(off) < n) {
            return false;
        }
        std::memcpy(dst, whole.data() + static_cast<std::size_t>(off), n);
        return true;
    };
    auto listed = parse(read_n, whole.size(), whole.size());
    listed.extra_bytes_read = 0;
    return listed;
}

PeDeepList list_pe_deep(std::istream& in, std::uint64_t file_size, std::uint64_t already_read) {
    auto read_n = [&](std::uint64_t off, unsigned char* dst, std::size_t n) {
        return read_at(in, off, dst, n);
    };
    return parse(read_n, file_size, already_read);
}

PeLinksList list_pe_links(std::span<const unsigned char> whole) {
    auto read = [&](std::uint64_t off, unsigned char* dst, std::size_t n) -> std::size_t {
        std::memcpy(dst, whole.data() + static_cast<std::size_t>(off), n);
        return n;
    };
    return parse_links(read, whole.size(), whole.size());
}

PeLinksList list_pe_links(std::istream& in, std::span<const unsigned char> prefix, std::uint64_t file_size) {
    auto read = [&](std::uint64_t off, unsigned char* dst, std::size_t n) -> std::size_t {
        if (off <= prefix.size() && n <= prefix.size() - off) {
            std::memcpy(dst, prefix.data() + static_cast<std::size_t>(off), n);
            return n;
        }
        const auto max_off = static_cast<std::uint64_t>(std::numeric_limits<std::streamoff>::max());
        if (off > max_off || n > max_off - off) {
            return 0;
        }
        in.clear();
        in.seekg(static_cast<std::streamoff>(off), std::ios::beg);
        if (!in) {
            return 0;
        }
        in.read(reinterpret_cast<char*>(dst), static_cast<std::streamsize>(n));
        return static_cast<std::size_t>(in.gcount());
    };
    return parse_links(read, file_size, prefix.size());
}

}  // namespace headx::core
