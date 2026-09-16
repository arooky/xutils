#include "duration.hpp"

#include <cctype>
#include <string>

namespace watchfile::core {

ParsedDuration parse_duration(std::string_view input) {
    ParsedDuration out;
    if (input.empty()) {
        out.error = "duration 不能为空";
        return out;
    }
    if (input == "0") {
        out.value = std::chrono::milliseconds{0};
        return out;
    }
    if (input[0] == '-' || input[0] == '+') {
        out.error = "非法 duration：" + std::string(input);
        return out;
    }

    std::size_t i = 0;
    while (i < input.size() && std::isdigit(static_cast<unsigned char>(input[i])) != 0) {
        ++i;
    }
    if (i == 0 || i == input.size()) {
        out.error = "非法 duration：" + std::string(input);
        return out;
    }

    unsigned long long n = 0;
    try {
        n = std::stoull(std::string(input.substr(0, i)));
    } catch (...) {
        out.error = "非法 duration：" + std::string(input);
        return out;
    }

    const auto unit = input.substr(i);
    std::chrono::milliseconds ms{0};
    if (unit == "ms") {
        ms = std::chrono::milliseconds{static_cast<std::chrono::milliseconds::rep>(n)};
    } else if (unit == "s") {
        ms = std::chrono::seconds{static_cast<std::chrono::seconds::rep>(n)};
    } else if (unit == "m") {
        ms = std::chrono::minutes{static_cast<std::chrono::minutes::rep>(n)};
    } else {
        out.error = "非法 duration：" + std::string(input);
        return out;
    }
    out.value = ms;
    return out;
}

}  // namespace watchfile::core
