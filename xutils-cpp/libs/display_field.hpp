#pragma once

#include <string>
#include <string_view>

namespace xutils {

// 仅用于人读字段。识别完整 UTF-8 序列，避免把中文的续字节当作 C1 控制字符。
inline std::string display_field(std::string_view text) {
    constexpr char hex[] = "0123456789abcdef";
    std::string out;
    out.reserve(text.size());
    auto escape_byte = [&](unsigned char byte) {
        out += "\\x";
        out += hex[byte >> 4];
        out += hex[byte & 15];
    };
    while (!text.empty()) {
        const auto first = static_cast<unsigned char>(text.front());
        if (first < 0x80) {
            if (first == '\\') out += "\\\\";
            else if (first == '\n') out += "\\n";
            else if (first == '\r') out += "\\r";
            else if (first == '\t') out += "\\t";
            else if (first < 0x20 || first == 0x7f) escape_byte(first);
            else out += text.front();
            text.remove_prefix(1);
            continue;
        }

        const std::size_t width = first < 0xe0 ? 2 : first < 0xf0 ? 3 : 4;
        unsigned cp = first & (0x7fu >> width);
        bool valid = first >= 0xc2 && first <= 0xf4 && text.size() >= width;
        for (std::size_t i = 1; valid && i < width; ++i) {
            const auto next = static_cast<unsigned char>(text[i]);
            valid = (next & 0xc0) == 0x80;
            cp = (cp << 6) | (next & 0x3fu);
        }
        if (!valid || (width == 3 && cp < 0x800) || (width == 4 && cp < 0x10000) ||
            (cp >= 0xd800 && cp <= 0xdfff) || cp > 0x10ffff) {
            escape_byte(first);
            text.remove_prefix(1);
            continue;
        }
        // C1、行段分隔符及 Unicode 双向控制符。
        if (cp <= 0x9f || cp == 0x061c || cp == 0x200e || cp == 0x200f ||
            (cp >= 0x2028 && cp <= 0x202e) || (cp >= 0x2066 && cp <= 0x2069)) {
            out += "\\u";
            for (int shift = 12; shift >= 0; shift -= 4) out += hex[(cp >> shift) & 15];
        } else {
            out += text.substr(0, width);
        }
        text.remove_prefix(width);
    }
    return out;
}

}  // namespace xutils
