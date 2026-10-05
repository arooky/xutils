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

}  // namespace watchfile::core
