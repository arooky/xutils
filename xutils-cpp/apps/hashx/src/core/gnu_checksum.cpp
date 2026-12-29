#include "gnu_checksum.hpp"

#include "algorithm.hpp"
#include "fsx.hpp"
#include "stream_read.hpp"
#include <sstream>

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

ParseGnuResult parse_gnu_checksum_stream(std::istream& input) {
    ParseGnuResult parsed;
    std::optional<Algorithm> algorithm;
    std::string failure;
    bool first = true;
    const bool read_ok = read_stream_records(input, '\n', [&](std::string_view line, bool) {
        if (first) { line = skip_bom(line); first = false; }
        if (!line.empty() && line.back() == '\r') line.remove_suffix(1);
        if (line.empty()) return true;
        std::size_t length = 0;
        while (length < line.size() && is_hex_char(static_cast<unsigned char>(line[length]))) ++length;
        const auto derived = algorithm_from_hex_length(length);
        if (!derived || length + 1 >= line.size() || line[length] != ' ' ||
            (line[length + 1] != ' ' && line[length + 1] != '*')) failure = "GNU 清单行不是合法校验和格式";
        else if (length + 2 == line.size()) failure = "GNU 清单行缺少路径";
        else if (line.find('\0', length + 2) != std::string_view::npos) failure = "GNU 清单行的路径不能包含 NUL";
#ifdef _WIN32
        else if (!valid_utf8(line.substr(length + 2))) failure = "Windows 上的 GNU 清单路径必须是合法 UTF-8";
#endif
        else if (algorithm && *algorithm != *derived) failure = "GNU 清单含多种摘要长度";
        if (!failure.empty()) return false;
        algorithm = derived;
        parsed.file.files.push_back({to_lower_ascii(line.substr(0, length)), std::string(line.substr(length + 2))});
        return true;
    });
    if (!read_ok) { parsed.error_code = "io_error"; parsed.error_message = "读取清单失败"; return parsed; }
    if (!failure.empty()) return fail_gnu(failure);
    if (!algorithm) return fail_gnu("GNU 清单没有有效校验和行");
    parsed.file.algorithm = algorithm_name(*algorithm);
    parsed.ok = true;
    return parsed;
}

ParseGnuResult parse_gnu_checksum(std::string_view text) {
    std::istringstream input{std::string(text)};
    return parse_gnu_checksum_stream(input);
}

}  // namespace hashx::core