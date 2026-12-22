#include "duration.hpp"

#include <cctype>
#include <limits>
#include <string>

namespace watchfile::core {
namespace {

using MillisecondsRep = std::chrono::milliseconds::rep;

// rep 是有符号整数，且上限必须能放进 unsigned long long，才能在转型和乘法之前比较。
static_assert(std::numeric_limits<MillisecondsRep>::is_signed);
static_assert(std::numeric_limits<MillisecondsRep>::digits <= std::numeric_limits<unsigned long long>::digits);

constexpr unsigned long long kMillisecondsPerSecond = 1000ULL;
constexpr unsigned long long kMillisecondsPerMinute = 60ULL * kMillisecondsPerSecond;

// count * factor 能否落入 milliseconds::rep。先除后比，避免无符号乘法回绕。
bool fits_milliseconds(unsigned long long count, unsigned long long factor) {
    const auto limit = static_cast<unsigned long long>(std::numeric_limits<MillisecondsRep>::max());
    if (factor == 0 || count > limit / factor) {
        return false;
    }
    return true;
}

ParsedDuration reject(std::string_view input) {
    ParsedDuration out;
    out.error = "非法 duration：" + std::string(input);
    return out;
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
    if (unit == "ms") {
        // 构造前拒绝无法装入有符号 rep 的值，避免无符号转有符号回绕。
        if (!fits_milliseconds(n, 1)) {
            return reject(input);
        }
        out.value = std::chrono::milliseconds{static_cast<MillisecondsRep>(n)};
        return out;
    }
    if (unit == "s") {
        // 换算成毫秒前拒绝 n * 1000 超出 rep 的值。
        if (!fits_milliseconds(n, kMillisecondsPerSecond)) {
            return reject(input);
        }
        out.value = std::chrono::milliseconds{static_cast<MillisecondsRep>(n * kMillisecondsPerSecond)};
        return out;
    }
    if (unit == "m") {
        // 换算成毫秒前拒绝 n * 60000 超出 rep 的值。
        if (!fits_milliseconds(n, kMillisecondsPerMinute)) {
            return reject(input);
        }
        out.value = std::chrono::milliseconds{static_cast<MillisecondsRep>(n * kMillisecondsPerMinute)};
        return out;
    }
    out.error = "非法 duration：" + std::string(input);
    return out;
}

std::chrono::milliseconds remaining_wait(std::chrono::milliseconds budget, std::chrono::steady_clock::duration elapsed) {
    const auto spent = std::chrono::duration_cast<std::chrono::milliseconds>(elapsed);
    return spent >= budget ? std::chrono::milliseconds::zero() : budget - spent;
}

int wait_slice_ms(std::chrono::milliseconds remaining) {
    constexpr int limit = std::numeric_limits<int>::max();
    if (remaining.count() <= 0) {
        return 0;
    }
    return remaining.count() > limit ? limit : static_cast<int>(remaining.count());
}

}  // namespace watchfile::core
