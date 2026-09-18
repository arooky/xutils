#include "gnu_checksum.hpp"

#include "algorithm.hpp"

#include <cctype>
#include <optional>
#include <string_view>

namespace hashx::core {
namespace {

std::string_view skip_bom(std::string_view text) {
    if (text.size() >= 3 && static_cast<unsigned char>(text[0]) == 0xEF &&
        static_cast<unsigned char>(text[1]) == 0xBB && static_cast<unsigned char>(text[2]) == 0xBF) {
        text.remove_prefix(3);
    }
    return text;
}

std::string_view skip_ws(std::string_view text) {
    while (!text.empty()) {
        const auto c = static_cast<unsigned char>(text[0]);
        if (c != ' ' && c != '\t' && c != '\n' && c != '\r') {
            break;
        }
        text.remove_prefix(1);
    }
    return text;
}

bool is_hex_char(unsigned char c) {
    return std::isxdigit(c) != 0;
}

std::string to_lower_ascii(std::string_view in) {
    std::string out(in);
    for (char& ch : out) {
        ch = static_cast<char>(std::tolower(static_cast<unsigned char>(ch)));
    }
    return out;
}

ParseGnuResult fail_gnu(std::string_view message) {
    ParseGnuResult r;
    r.error_code = "invalid_manifest";
    r.error_message = std::string(message);
    return r;
}

}  // namespace

bool looks_like_json_object(std::string_view text) {
    text = skip_ws(skip_bom(text));
    return !text.empty() && text[0] == '{';
}

ParseGnuResult parse_gnu_checksum(std::string_view text) {
    text = skip_bom(text);
    std::optional<Algorithm> algo;
    ParseGnuResult parsed;
    bool any = false;

    std::size_t i = 0;
    while (i < text.size()) {
        const auto nl = text.find('\n', i);
        auto line = text.substr(i, nl == std::string_view::npos ? text.size() - i : nl - i);
        i = nl == std::string_view::npos ? text.size() : nl + 1;
        if (!line.empty() && line.back() == '\r') {
            line.remove_suffix(1);
        }
        if (line.empty()) {
            continue;
        }

        std::size_t hex_len = 0;
        while (hex_len < line.size() && is_hex_char(static_cast<unsigned char>(line[hex_len]))) {
            ++hex_len;
        }
        const auto derived = algorithm_from_hex_length(hex_len);
        if (!derived) {
            return fail_gnu("GNU 清单行不是合法校验和格式");
        }
        if (hex_len >= line.size() || line[hex_len] != ' ' || hex_len + 1 >= line.size()) {
            return fail_gnu("GNU 清单行不是合法校验和格式");
        }
        const char mark = line[hex_len + 1];
        if (mark != ' ' && mark != '*') {
            return fail_gnu("GNU 清单行不是合法校验和格式");
        }
        const auto path = line.substr(hex_len + 2);
        if (path.empty()) {
            return fail_gnu("GNU 清单行缺少路径");
        }
        if (algo && *algo != *derived) {
            return fail_gnu("GNU 清单含多种摘要长度");
        }
        algo = derived;

        GnuChecksumLine row;
        row.hash = to_lower_ascii(line.substr(0, hex_len));
        row.path = std::string(path);
        parsed.file.files.push_back(std::move(row));
        any = true;
    }

    if (!any || !algo) {
        return fail_gnu("GNU 清单没有有效校验和行");
    }
    parsed.file.algorithm = algorithm_name(*algo);
    parsed.ok = true;
    return parsed;
}

}  // namespace hashx::core
