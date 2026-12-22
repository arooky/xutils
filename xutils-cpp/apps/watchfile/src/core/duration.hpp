#pragma once

#include <chrono>
#include <optional>
#include <string>
#include <string_view>

namespace watchfile::core {

struct ParsedDuration {
    std::optional<std::chrono::milliseconds> value;
    std::string error;
};

// 非负整数 + ms/s/m，或单独的 0。0 / 0ms / 0s / 0m 合法。
// stoull 成功后仍须落入 milliseconds::rep；单位换算超出上限时 value 为空。
ParsedDuration parse_duration(std::string_view input);

// 保留毫秒预算，只转换已流逝的整毫秒，避免把极大时限放大到时钟刻度。
std::chrono::milliseconds remaining_wait(std::chrono::milliseconds budget, std::chrono::steady_clock::duration elapsed);

// 有限等待分段，避开 poll 的负值和 Windows 的 INFINITE。分段到期后由调用方重算余量。
int wait_slice_ms(std::chrono::milliseconds remaining);

}  // namespace watchfile::core
