#pragma once

#include <cstddef>
#include <string_view>

namespace headx::core {

// 严格 UTF-8：拒绝超长编码、代理项、超过 U+10FFFF 的码点与截断序列。空串合法。
inline bool strict_utf8(std::string_view s) {
    const auto* p = reinterpret_cast<const unsigned char*>(s.data());
    const auto* end = p + s.size();
    while (p < end) {
        const unsigned char c = *p;
        if (c <= 0x7F) {
            ++p;
            continue;
        }
        int need = 0;
        unsigned char lo = 0x80;
        unsigned char hi = 0xBF;
        if (c >= 0xC2 && c <= 0xDF) {
            need = 1;
        } else if (c == 0xE0) {
            need = 2;
            lo = 0xA0;
        } else if ((c >= 0xE1 && c <= 0xEC) || (c >= 0xEE && c <= 0xEF)) {
            need = 2;
        } else if (c == 0xED) {
            need = 2;
            hi = 0x9F;
        } else if (c == 0xF0) {
            need = 3;
            lo = 0x90;
        } else if (c >= 0xF1 && c <= 0xF3) {
            need = 3;
        } else if (c == 0xF4) {
            need = 3;
            hi = 0x8F;
        } else {
            return false;
        }
        if (end - p < static_cast<std::ptrdiff_t>(need) + 1) {
            return false;
        }
        for (int i = 1; i <= need; ++i) {
            const unsigned char cc = p[i];
            const unsigned char min_b = i == 1 ? lo : static_cast<unsigned char>(0x80);
            const unsigned char max_b = i == 1 ? hi : static_cast<unsigned char>(0xBF);
            if (cc < min_b || cc > max_b) {
                return false;
            }
        }
        p += static_cast<std::size_t>(need) + 1;
    }
    return true;
}

}  // namespace headx::core
