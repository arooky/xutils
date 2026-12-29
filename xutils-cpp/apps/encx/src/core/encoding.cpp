#include "encoding.hpp"

#include <iconv.h>

#include <algorithm>
#include <cerrno>
#include <cstring>

namespace encx::core {
namespace {

std::string to_lower_ascii(std::string_view s) {
    std::string o(s);
    for (char& c : o) {
        if (c >= 'A' && c <= 'Z') {
            c = static_cast<char>(c - 'A' + 'a');
        }
    }
    return o;
}

std::string hex_lower(std::span<const std::byte> b) {
    static constexpr char kHex[] = "0123456789abcdef";
    std::string o;
    o.resize(b.size() * 2);
    for (std::size_t i = 0; i < b.size(); ++i) {
        const unsigned v = static_cast<unsigned>(b[i]);
        o[i * 2] = kHex[v >> 4];
        o[i * 2 + 1] = kHex[v & 0x0f];
    }
    return o;
}

bool starts_with(std::span<const std::byte> b, std::initializer_list<unsigned char> prefix) {
    if (b.size() < prefix.size()) {
        return false;
    }
    std::size_t i = 0;
    for (unsigned char c : prefix) {
        if (static_cast<unsigned char>(b[i++]) != c) {
            return false;
        }
    }
    return true;
}

bool utf8_next(std::span<const std::byte> bytes, std::size_t& i, char32_t& cp) {
    if (i >= bytes.size()) {
        return false;
    }
    const unsigned char c0 = static_cast<unsigned char>(bytes[i]);
    if (c0 < 0x80) {
        cp = c0;
        ++i;
        return true;
    }
    int need = 0;
    char32_t min_cp = 0;
    if ((c0 & 0xe0) == 0xc0) {
        need = 1;
        cp = c0 & 0x1f;
        min_cp = 0x80;
    } else if ((c0 & 0xf0) == 0xe0) {
        need = 2;
        cp = c0 & 0x0f;
        min_cp = 0x800;
    } else if ((c0 & 0xf8) == 0xf0) {
        need = 3;
        cp = c0 & 0x07;
        min_cp = 0x10000;
    } else {
        return false;
    }
    if (i + static_cast<std::size_t>(need) >= bytes.size()) {
        return false;
    }
    ++i;
    for (int n = 0; n < need; ++n) {
        const unsigned char cx = static_cast<unsigned char>(bytes[i]);
        if ((cx & 0xc0) != 0x80) {
            return false;
        }
        cp = (cp << 6) | (cx & 0x3f);
        ++i;
    }
    if (cp < min_cp || cp > 0x10ffff || (cp >= 0xd800 && cp <= 0xdfff)) {
        return false;
    }
    return true;
}

void utf8_append(std::string& out, char32_t cp) {
    if (cp < 0x80) {
        out.push_back(static_cast<char>(cp));
    } else if (cp < 0x800) {
        out.push_back(static_cast<char>(0xc0 | (cp >> 6)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3f)));
    } else if (cp < 0x10000) {
        out.push_back(static_cast<char>(0xe0 | (cp >> 12)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3f)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3f)));
    } else {
        out.push_back(static_cast<char>(0xf0 | (cp >> 18)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3f)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3f)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3f)));
    }
}

bool decode_utf16(std::span<const std::byte> bytes, bool le, bool skip_bom, std::string& utf8) {
    std::size_t i = 0;
    if (skip_bom && bytes.size() >= 2) {
        const unsigned b0 = static_cast<unsigned char>(bytes[0]);
        const unsigned b1 = static_cast<unsigned char>(bytes[1]);
        const bool bom_le = b0 == 0xff && b1 == 0xfe;
        const bool bom_be = b0 == 0xfe && b1 == 0xff;
        if ((le && bom_le) || (!le && bom_be)) {
            i = 2;
        }
    }
    if ((bytes.size() - i) % 2 != 0) {
        return false;
    }
    utf8.clear();
    while (i + 1 < bytes.size()) {
        unsigned u = le ? (static_cast<unsigned char>(bytes[i]) | (static_cast<unsigned>(bytes[i + 1]) << 8))
                        : (static_cast<unsigned char>(bytes[i + 1]) | (static_cast<unsigned>(bytes[i]) << 8));
        i += 2;
        char32_t cp = 0;
        if (u >= 0xd800 && u <= 0xdbff) {
            if (i + 1 >= bytes.size()) {
                return false;
            }
            unsigned u2 = le ? (static_cast<unsigned char>(bytes[i]) | (static_cast<unsigned>(bytes[i + 1]) << 8))
                             : (static_cast<unsigned char>(bytes[i + 1]) | (static_cast<unsigned>(bytes[i]) << 8));
            i += 2;
            if (u2 < 0xdc00 || u2 > 0xdfff) {
                return false;
            }
            cp = 0x10000 + (((u - 0xd800) << 10) | (u2 - 0xdc00));
        } else if (u >= 0xdc00 && u <= 0xdfff) {
            return false;
        } else {
            cp = u;
        }
        utf8_append(utf8, cp);
    }
    return true;
}

void encode_utf16(std::string_view utf8, bool le, bool emit_bom, std::vector<std::byte>& out) {
    out.clear();
    if (emit_bom) {
        if (le) {
            out.push_back(std::byte{0xff});
            out.push_back(std::byte{0xfe});
        } else {
            out.push_back(std::byte{0xfe});
            out.push_back(std::byte{0xff});
        }
    }
    const auto bytes = std::span<const std::byte>(reinterpret_cast<const std::byte*>(utf8.data()), utf8.size());
    std::size_t i = 0;
    char32_t cp = 0;
    while (i < bytes.size()) {
        if (!utf8_next(bytes, i, cp)) {
            break;
        }
        auto put16 = [&](unsigned u) {
            if (le) {
                out.push_back(std::byte{static_cast<unsigned char>(u & 0xff)});
                out.push_back(std::byte{static_cast<unsigned char>((u >> 8) & 0xff)});
            } else {
                out.push_back(std::byte{static_cast<unsigned char>((u >> 8) & 0xff)});
                out.push_back(std::byte{static_cast<unsigned char>(u & 0xff)});
            }
        };
        if (cp < 0x10000) {
            put16(static_cast<unsigned>(cp));
        } else {
            cp -= 0x10000;
            put16(static_cast<unsigned>(0xd800 + (cp >> 10)));
            put16(static_cast<unsigned>(0xdc00 + (cp & 0x3ff)));
        }
    }
}

// exact：拒绝 iconv 报告的非可逆次数，并要求反向转换得到原字节。
// GNU libiconv 与 glibc 都会在成功返回值仍为 0 时丢掉 Unicode 标签字符；
// glibc 的 SHIFT_JIS 还会把 U+005C / U+007E 收成 0x5C / 0x7E，解码却得到日元与上划线。
bool iconv_convert(const char* from, const char* to, std::string_view in, std::string& out, bool exact) {
    iconv_t cd = iconv_open(to, from);
    if (cd == reinterpret_cast<iconv_t>(-1)) {
        return false;
    }
    std::string in_buf(in);
    char empty_in = 0;
    char* in_ptr = in_buf.empty() ? &empty_in : in_buf.data();
    std::size_t in_left = in_buf.size();
    const std::size_t limit = std::max<std::size_t>(in_buf.size() * 8 + 64, 64);
    std::string buf(std::max<std::size_t>(in_buf.size() * 4 + 16, 32), '\0');
    char* out_ptr = buf.data();
    std::size_t out_left = buf.size();
    std::size_t irreversible = 0;
    while (in_left > 0) {
        errno = 0;
        const std::size_t n = iconv(cd, &in_ptr, &in_left, &out_ptr, &out_left);
        if (n == static_cast<std::size_t>(-1)) {
            if (errno == E2BIG && buf.size() < limit) {
                const std::size_t produced = buf.size() - out_left;
                buf.resize(std::min(buf.size() * 2, limit));
                out_ptr = buf.data() + produced;
                out_left = buf.size() - produced;
                continue;
            }
            iconv_close(cd);
            return false;
        }
        irreversible += n;
    }
    errno = 0;
    const std::size_t flushed = iconv(cd, nullptr, nullptr, &out_ptr, &out_left);
    if (flushed == static_cast<std::size_t>(-1)) {
        iconv_close(cd);
        return false;
    }
    irreversible += flushed;
    iconv_close(cd);
    if (exact && irreversible != 0) {
        return false;
    }
    std::string produced(buf.data(), buf.size() - out_left);
    if (exact) {
        std::string back;
        if (!iconv_convert(to, from, produced, back, false) || back != in) {
            return false;
        }
    }
    out = std::move(produced);
    return true;
}

Encoding guess_utf16_no_bom(std::span<const std::byte> bytes) {
    if (bytes.size() < 4 || (bytes.size() % 2) != 0) {
        return Encoding::Unknown;
    }
    std::size_t le_nuls = 0;
    std::size_t be_nuls = 0;
    const std::size_t pairs = bytes.size() / 2;
    for (std::size_t i = 0; i + 1 < bytes.size(); i += 2) {
        if (static_cast<unsigned char>(bytes[i + 1]) == 0) {
            ++le_nuls;
        }
        if (static_cast<unsigned char>(bytes[i]) == 0) {
            ++be_nuls;
        }
    }
    if (le_nuls > pairs / 3 && le_nuls > be_nuls * 2) {
        return Encoding::Utf16Le;
    }
    if (be_nuls > pairs / 3 && be_nuls > le_nuls * 2) {
        return Encoding::Utf16Be;
    }
    return Encoding::Unknown;
}

bool contains_nul(std::span<const std::byte> bytes) {
    return std::find(bytes.begin(), bytes.end(), std::byte{0}) != bytes.end();
}

}  // namespace

std::string encoding_name(Encoding enc) {
    switch (enc) {
        case Encoding::Utf8:
            return "utf-8";
        case Encoding::Utf8Bom:
            return "utf-8-bom";
        case Encoding::Utf16Le:
            return "utf-16le";
        case Encoding::Utf16Be:
            return "utf-16be";
        case Encoding::Gbk:
            return "gbk";
        case Encoding::Gb18030:
            return "gb18030";
        case Encoding::Iso88591:
            return "iso-8859-1";
        case Encoding::ShiftJis:
            return "shift-jis";
        case Encoding::Cp932:
            return "cp932";
        case Encoding::Windows1252:
            return "windows-1252";
        case Encoding::Binary:
            return "binary";
        case Encoding::Unknown:
            return "unknown";
    }
    return "unknown";
}

std::string encoding_human(Encoding enc) {
    switch (enc) {
        case Encoding::Utf8:
            return "UTF-8";
        case Encoding::Utf8Bom:
            return "UTF-8 with BOM";
        case Encoding::Utf16Le:
            return "UTF-16LE";
        case Encoding::Utf16Be:
            return "UTF-16BE";
        case Encoding::Gbk:
            return "GBK";
        case Encoding::Gb18030:
            return "GB18030";
        case Encoding::Iso88591:
            return "ISO-8859-1";
        case Encoding::ShiftJis:
            return "Shift_JIS";
        case Encoding::Cp932:
            return "CP932";
        case Encoding::Windows1252:
            return "Windows-1252";
        case Encoding::Binary:
            return "binary";
        case Encoding::Unknown:
            return "unknown";
    }
    return "unknown";
}

std::string newline_name(Newline nl) {
    switch (nl) {
        case Newline::Lf:
            return "lf";
        case Newline::Crlf:
            return "crlf";
        case Newline::Cr:
            return "cr";
        case Newline::Mixed:
            return "mixed";
        case Newline::None:
            return "none";
    }
    return "none";
}

std::string newline_human(Newline nl) {
    switch (nl) {
        case Newline::Lf:
            return "LF";
        case Newline::Crlf:
            return "CRLF";
        case Newline::Cr:
            return "CR";
        case Newline::Mixed:
            return "mixed";
        case Newline::None:
            return "none";
    }
    return "none";
}

std::optional<Encoding> parse_encoding(std::string_view name) {
    const auto n = to_lower_ascii(name);
    if (n == "utf-8" || n == "utf8") {
        return Encoding::Utf8;
    }
    if (n == "utf-8-bom" || n == "utf8-bom") {
        return Encoding::Utf8Bom;
    }
    if (n == "utf-16le" || n == "utf-16-le" || n == "utf16le") {
        return Encoding::Utf16Le;
    }
    if (n == "utf-16be" || n == "utf-16-be" || n == "utf16be") {
        return Encoding::Utf16Be;
    }
    if (n == "gbk") {
        return Encoding::Gbk;
    }
    if (n == "gb18030" || n == "gb-18030") {
        return Encoding::Gb18030;
    }
    return std::nullopt;
}

std::optional<Encoding> parse_convert_encoding(std::string_view name) {
    if (const auto base = parse_encoding(name)) {
        return base;
    }
    const auto n = to_lower_ascii(name);
    if (n == "iso-8859-1" || n == "latin-1" || n == "latin1") {
        return Encoding::Iso88591;
    }
    if (n == "shift-jis" || n == "shift_jis" || n == "sjis") {
        return Encoding::ShiftJis;
    }
    if (n == "cp932" || n == "ms932") {
        return Encoding::Cp932;
    }
    if (n == "windows-1252" || n == "cp1252") {
        return Encoding::Windows1252;
    }
    return std::nullopt;
}

const char* linked_iconv_backend() {
#ifdef _LIBICONV_VERSION
    if (_LIBICONV_VERSION == 0x0112) {
        return "gnu-libiconv-1.18";
    }
    return "gnu-libiconv-other";
#else
    return "glibc";
#endif
}

std::optional<Newline> parse_newline(std::string_view name) {
    const auto n = to_lower_ascii(name);
    if (n == "lf") {
        return Newline::Lf;
    }
    if (n == "crlf") {
        return Newline::Crlf;
    }
    if (n == "cr") {
        return Newline::Cr;
    }
    if (n == "none") {
        return Newline::None;
    }
    return std::nullopt;
}

bool is_text_encoding(Encoding enc) {
    return enc == Encoding::Utf8 || enc == Encoding::Utf8Bom || enc == Encoding::Utf16Le || enc == Encoding::Utf16Be ||
           enc == Encoding::Gbk || enc == Encoding::Gb18030;
}

static bool validate_utf8(std::span<const std::byte> bytes, bool& ascii_only) {
    ascii_only = true;
    std::size_t i = 0;
    char32_t cp = 0;
    while (i < bytes.size()) {
        if (!utf8_next(bytes, i, cp)) {
            return false;
        }
        if (cp > 0x7f) ascii_only = false;
    }
    return true;
}

bool is_valid_utf8(std::span<const std::byte> bytes) {
    bool ascii_only;
    return validate_utf8(bytes, ascii_only);
}

bool is_valid_gbk_bytes(std::span<const std::byte> bytes) {
    bool has_db = false;
    for (std::size_t i = 0; i < bytes.size();) {
        const unsigned char c = static_cast<unsigned char>(bytes[i]);
        if (c <= 0x7f) {
            ++i;
            continue;
        }
        if (c < 0x81 || c > 0xfe || i + 1 >= bytes.size()) {
            return false;
        }
        const unsigned char t = static_cast<unsigned char>(bytes[i + 1]);
        const bool ok_trail = (t >= 0x40 && t <= 0x7e) || (t >= 0x80 && t <= 0xfe);
        if (!ok_trail) {
            return false;
        }
        has_db = true;
        i += 2;
    }
    return has_db;
}

bool is_valid_gb18030_bytes(std::span<const std::byte> bytes) {
    bool has_four = false;
    for (std::size_t i = 0; i < bytes.size();) {
        const unsigned char c = static_cast<unsigned char>(bytes[i]);
        if (c <= 0x7f) {
            ++i;
            continue;
        }
        if (c < 0x81 || c > 0xfe) {
            return false;
        }
        if (i + 3 < bytes.size()) {
            const unsigned char b1 = static_cast<unsigned char>(bytes[i + 1]);
            const unsigned char b2 = static_cast<unsigned char>(bytes[i + 2]);
            const unsigned char b3 = static_cast<unsigned char>(bytes[i + 3]);
            if (b1 >= 0x30 && b1 <= 0x39 && b2 >= 0x81 && b2 <= 0xfe && b3 >= 0x30 && b3 <= 0x39) {
                has_four = true;
                i += 4;
                continue;
            }
        }
        if (i + 1 >= bytes.size()) {
            return false;
        }
        const unsigned char t = static_cast<unsigned char>(bytes[i + 1]);
        const bool ok_trail = (t >= 0x40 && t <= 0x7e) || (t >= 0x80 && t <= 0xfe);
        if (!ok_trail) {
            return false;
        }
        i += 2;
    }
    return has_four;
}

Newline detect_newline(std::string_view utf8) {
    bool has_lf = false;
    bool has_crlf = false;
    bool has_cr = false;
    for (std::size_t i = 0; i < utf8.size();) {
        if (utf8[i] == '\r' && i + 1 < utf8.size() && utf8[i + 1] == '\n') {
            has_crlf = true;
            i += 2;
        } else if (utf8[i] == '\n') {
            has_lf = true;
            ++i;
        } else if (utf8[i] == '\r') {
            has_cr = true;
            ++i;
        } else {
            ++i;
        }
    }
    const int n = (has_lf ? 1 : 0) + (has_crlf ? 1 : 0) + (has_cr ? 1 : 0);
    if (n == 0) {
        return Newline::None;
    }
    if (n > 1) {
        return Newline::Mixed;
    }
    if (has_lf) {
        return Newline::Lf;
    }
    if (has_crlf) {
        return Newline::Crlf;
    }
    return Newline::Cr;
}

std::string rewrite_newlines(std::string_view utf8, Newline target) {
    const char* nl = "\n";
    if (target == Newline::Crlf) {
        nl = "\r\n";
    } else if (target == Newline::Cr) {
        nl = "\r";
    }
    std::string out;
    out.reserve(utf8.size() + 8);
    for (std::size_t i = 0; i < utf8.size();) {
        if (utf8[i] == '\r' && i + 1 < utf8.size() && utf8[i + 1] == '\n') {
            out.append(nl);
            i += 2;
        } else if (utf8[i] == '\n' || utf8[i] == '\r') {
            out.append(nl);
            ++i;
        } else {
            out.push_back(utf8[i]);
            ++i;
        }
    }
    return out;
}

CodecResult decode_to_utf8(std::span<const std::byte> bytes, Encoding enc) {
    CodecResult r;
    switch (enc) {
        case Encoding::Utf8:
        case Encoding::Utf8Bom: {
            std::span<const std::byte> payload = bytes;
            if (starts_with(bytes, {0xef, 0xbb, 0xbf})) {
                payload = bytes.subspan(3);
            }
            if (!is_valid_utf8(payload)) {
                r.error = "不是合法 UTF-8";
                return r;
            }
            r.ok = true;
            r.utf8.assign(reinterpret_cast<const char*>(payload.data()), payload.size());
            return r;
        }
        case Encoding::Utf16Le:
        case Encoding::Utf16Be: {
            if (!decode_utf16(bytes, enc == Encoding::Utf16Le, true, r.utf8)) {
                r.error = "不是合法 UTF-16";
                r.utf8.clear();
                return r;
            }
            r.ok = true;
            return r;
        }
        case Encoding::Gbk: {
            std::string in(reinterpret_cast<const char*>(bytes.data()), bytes.size());
            if (!iconv_convert("GBK", "UTF-8", in, r.utf8, false)) {
                r.error = "不是合法 GBK";
                r.utf8.clear();
                return r;
            }
            r.ok = true;
            return r;
        }
        case Encoding::Gb18030: {
            std::string in(reinterpret_cast<const char*>(bytes.data()), bytes.size());
            if (!iconv_convert("GB18030", "UTF-8", in, r.utf8, false)) {
                r.error = "不是合法 GB18030";
                r.utf8.clear();
                return r;
            }
            r.ok = true;
            return r;
        }
        case Encoding::Iso88591: {
            std::string in(reinterpret_cast<const char*>(bytes.data()), bytes.size());
            if (!iconv_convert("ISO-8859-1", "UTF-8", in, r.utf8, true)) {
                r.error = "不是合法 ISO-8859-1";
                r.utf8.clear();
                return r;
            }
            r.ok = true;
            return r;
        }
        case Encoding::ShiftJis: {
            std::string in(reinterpret_cast<const char*>(bytes.data()), bytes.size());
            if (!iconv_convert("SHIFT_JIS", "UTF-8", in, r.utf8, true)) {
                r.error = "不是合法 Shift_JIS";
                r.utf8.clear();
                return r;
            }
            r.ok = true;
            return r;
        }
        case Encoding::Cp932:
        case Encoding::Windows1252: {
            const char* name = enc == Encoding::Cp932 ? "CP932" : "WINDOWS-1252";
            std::string in(reinterpret_cast<const char*>(bytes.data()), bytes.size());
            if ((enc == Encoding::Windows1252 && in.find_first_of("\x81\x8d\x8f\x90\x9d") != std::string::npos) ||
                !iconv_convert(name, "UTF-8", in, r.utf8, true)) {
                r.error = std::string("不是合法或可精确往返的 ") + name;
                r.utf8.clear();
                return r;
            }
            r.ok = true;
            return r;
        }
        default:
            r.error = "无法解码该编码";
            return r;
    }
}

std::optional<std::vector<std::byte>> encode_from_utf8(std::string_view utf8, Encoding enc) {
    std::vector<std::byte> out;
    switch (enc) {
        case Encoding::Utf8: {
            out.resize(utf8.size());
            if (!utf8.empty()) {
                std::memcpy(out.data(), utf8.data(), utf8.size());
            }
            return out;
        }
        case Encoding::Utf8Bom: {
            out.resize(3 + utf8.size());
            out[0] = std::byte{0xef};
            out[1] = std::byte{0xbb};
            out[2] = std::byte{0xbf};
            if (!utf8.empty()) {
                std::memcpy(out.data() + 3, utf8.data(), utf8.size());
            }
            return out;
        }
        case Encoding::Utf16Le:
            encode_utf16(utf8, true, false, out);
            return out;
        case Encoding::Utf16Be:
            encode_utf16(utf8, false, false, out);
            return out;
        case Encoding::Gbk: {
            std::string gbk;
            if (!iconv_convert("UTF-8", "GBK", utf8, gbk, false)) {
                return std::nullopt;
            }
            out.resize(gbk.size());
            if (!gbk.empty()) {
                std::memcpy(out.data(), gbk.data(), gbk.size());
            }
            return out;
        }
        case Encoding::Gb18030: {
            std::string gb;
            if (!iconv_convert("UTF-8", "GB18030", utf8, gb, false)) {
                return std::nullopt;
            }
            out.resize(gb.size());
            if (!gb.empty()) {
                std::memcpy(out.data(), gb.data(), gb.size());
            }
            return out;
        }
        case Encoding::Iso88591: {
            std::string latin1;
            if (!iconv_convert("UTF-8", "ISO-8859-1", utf8, latin1, true)) {
                return std::nullopt;
            }
            out.resize(latin1.size());
            if (!latin1.empty()) {
                std::memcpy(out.data(), latin1.data(), latin1.size());
            }
            return out;
        }
        case Encoding::ShiftJis: {
            std::string sjis;
            if (!iconv_convert("UTF-8", "SHIFT_JIS", utf8, sjis, true)) {
                return std::nullopt;
            }
            out.resize(sjis.size());
            if (!sjis.empty()) {
                std::memcpy(out.data(), sjis.data(), sjis.size());
            }
            return out;
        }
        case Encoding::Cp932:
        case Encoding::Windows1252: {
            const char* name = enc == Encoding::Cp932 ? "CP932" : "WINDOWS-1252";
            std::string encoded;
            if (!iconv_convert("UTF-8", name, utf8, encoded, true) ||
                (enc == Encoding::Windows1252 && encoded.find_first_of("\x81\x8d\x8f\x90\x9d") != std::string::npos)) {
                return std::nullopt;
            }
            out.resize(encoded.size());
            if (!encoded.empty()) {
                std::memcpy(out.data(), encoded.data(), encoded.size());
            }
            return out;
        }
        default:
            return std::nullopt;
    }
}

DetectResult detect(std::span<const std::byte> bytes) {
    DetectResult d;
    if (bytes.empty()) {
        d.basis = EncodingBasis::Empty;
        d.encoding = Encoding::Utf8;
        d.newline = Newline::None;
        d.valid_utf8 = true;
        d.binary = false;
        return d;
    }

    if (starts_with(bytes, {0xef, 0xbb, 0xbf})) {
        d.encoding = Encoding::Utf8Bom;
        d.basis = EncodingBasis::Bom;
        d.bom_hex = "efbbbf";
        const auto payload = bytes.subspan(3);
        d.valid_utf8 = is_valid_utf8(payload);
        auto decoded = decode_to_utf8(bytes, Encoding::Utf8Bom);
        if (decoded.ok) {
            d.newline = detect_newline(decoded.utf8);
        }
        return d;
    }
    if (starts_with(bytes, {0xff, 0xfe})) {
        d.encoding = Encoding::Utf16Le;
        d.basis = EncodingBasis::Bom;
        d.bom_hex = "fffe";
        auto decoded = decode_to_utf8(bytes, Encoding::Utf16Le);
        if (decoded.ok) {
            d.newline = detect_newline(decoded.utf8);
        }
        return d;
    }
    if (starts_with(bytes, {0xfe, 0xff})) {
        d.encoding = Encoding::Utf16Be;
        d.basis = EncodingBasis::Bom;
        d.bom_hex = "feff";
        auto decoded = decode_to_utf8(bytes, Encoding::Utf16Be);
        if (decoded.ok) {
            d.newline = detect_newline(decoded.utf8);
        }
        return d;
    }

    const Encoding u16 = guess_utf16_no_bom(bytes);
    if (u16 == Encoding::Utf16Le || u16 == Encoding::Utf16Be) {
        d.encoding = u16;
        d.basis = EncodingBasis::Heuristic;
        auto decoded = decode_to_utf8(bytes, u16);
        if (decoded.ok) {
            d.newline = detect_newline(decoded.utf8);
        }
        return d;
    }

    if (contains_nul(bytes)) {
        d.encoding = Encoding::Binary;
        d.basis = EncodingBasis::Binary;
        d.binary = true;
        d.newline = Newline::None;
        return d;
    }

    bool ascii_only;
    if (validate_utf8(bytes, ascii_only)) {
        d.encoding = Encoding::Utf8;
        d.basis = ascii_only ? EncodingBasis::Ascii : EncodingBasis::Utf8;
        d.valid_utf8 = true;
        std::string_view sv(reinterpret_cast<const char*>(bytes.data()), bytes.size());
        d.newline = detect_newline(sv);
        return d;
    }

    if (is_valid_gbk_bytes(bytes)) {
        d.encoding = Encoding::Gbk;
        d.basis = EncodingBasis::Heuristic;
        auto decoded = decode_to_utf8(bytes, Encoding::Gbk);
        if (decoded.ok) {
            d.newline = detect_newline(decoded.utf8);
        }
        return d;
    }

    if (is_valid_gb18030_bytes(bytes)) {
        d.encoding = Encoding::Gb18030;
        d.basis = EncodingBasis::Heuristic;
        auto decoded = decode_to_utf8(bytes, Encoding::Gb18030);
        if (decoded.ok) {
            d.newline = detect_newline(decoded.utf8);
        }
        return d;
    }

    d.encoding = Encoding::Unknown;
    d.newline = Newline::None;
    return d;
}

bool is_reportable_control(char32_t cp) {
    if (cp == 0x09 || cp == 0x0A || cp == 0x0D) {
        return false;
    }
    if (cp <= 0x1F) {
        return true;
    }
    if (cp == 0x7F) {
        return true;
    }
    return cp >= 0x80 && cp <= 0x9F;
}

std::uint64_t count_control_characters(std::span<const std::byte> bytes, Encoding enc) {
    auto count_raw = [](std::span<const std::byte> raw) -> std::uint64_t {
        std::uint64_t n = 0;
        for (const auto b : raw) {
            if (is_reportable_control(static_cast<unsigned char>(b))) {
                ++n;
            }
        }
        return n;
    };
    auto next_cp = [](std::span<const std::byte> u8, std::size_t& i, char32_t& cp) -> bool {
        if (i >= u8.size()) {
            return false;
        }
        const unsigned char c0 = static_cast<unsigned char>(u8[i]);
        if (c0 < 0x80) {
            cp = c0;
            ++i;
            return true;
        }
        int need = 0;
        if ((c0 & 0xe0) == 0xc0) {
            need = 1;
            cp = c0 & 0x1f;
        } else if ((c0 & 0xf0) == 0xe0) {
            need = 2;
            cp = c0 & 0x0f;
        } else if ((c0 & 0xf8) == 0xf0) {
            need = 3;
            cp = c0 & 0x07;
        } else {
            return false;
        }
        if (i + static_cast<std::size_t>(need) >= u8.size()) {
            return false;
        }
        ++i;
        for (int n = 0; n < need; ++n) {
            const unsigned char cx = static_cast<unsigned char>(u8[i]);
            if ((cx & 0xc0) != 0x80) {
                return false;
            }
            cp = (cp << 6) | (cx & 0x3f);
            ++i;
        }
        return true;
    };

    if (is_text_encoding(enc)) {
        const auto decoded = decode_to_utf8(bytes, enc);
        if (decoded.ok) {
            const auto utf8_bytes = std::span<const std::byte>(
                reinterpret_cast<const std::byte*>(decoded.utf8.data()), decoded.utf8.size());
            std::size_t i = 0;
            std::uint64_t n = 0;
            while (i < utf8_bytes.size()) {
                const std::size_t before = i;
                char32_t cp = 0;
                if (!next_cp(utf8_bytes, i, cp)) {
                    cp = static_cast<unsigned char>(utf8_bytes[before]);
                    i = before + 1;
                }
                if (is_reportable_control(cp)) {
                    ++n;
                }
            }
            return n;
        }
    }
    return count_raw(bytes);
}

}  // namespace encx::core
