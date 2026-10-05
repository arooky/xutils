#include "duration.hpp"

#include <cctype>
#include <string>

namespace proctree::core {
namespace {

// 先与 milliseconds 上限比较，再构造时长。禁止把超界值转成有符号或先换成秒/分再乘回毫秒。
bool fits_milliseconds(unsigned long long count, unsigned long long factor,
                       std::chrono::milliseconds& out) {
    const auto max_ms =
        static_cast<unsigned long long>(std::chrono::milliseconds::max().count());
    if (factor == 0 || count > max_ms / factor) {
        return false;
    }
    out = std::chrono::milliseconds{
        static_cast<std::chrono::milliseconds::rep>(count * factor)};
    return true;
}

}  // namespace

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
    unsigned long long factor = 0;
    if (unit == "ms") {
        factor = 1;
    } else if (unit == "s") {
        factor = 1000;
    } else if (unit == "m") {
        factor = 60000;
    } else {
        out.error = "非法 duration：" + std::string(input);
        return out;
    }

    std::chrono::milliseconds ms{0};
    if (!fits_milliseconds(n, factor, ms)) {
        out.error = "非法 duration：" + std::string(input);
        return out;
    }
    out.value = ms;
    return out;
}

}  // namespace proctree::core
