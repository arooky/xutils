#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>

namespace pidofx::core {

// Unix 秒 → UTC RFC3339（秒级，Z 后缀）。unix_sec < 0 返回空串。
std::string format_unix_utc_rfc3339(std::int64_t unix_sec);

// Windows FILETIME（1601-01-01 起 100ns）→ Unix 秒。早于 1970 返回 nullopt。
std::optional<std::int64_t> filetime_100ns_to_unix_sec(std::uint64_t ft_100ns);

// Linux starttime(ticks) + btime + CLK_TCK → Unix 秒。clk_tck<=0 返回 nullopt。
std::optional<std::int64_t> linux_starttime_to_unix_sec(std::uint64_t starttime_ticks, long clk_tck,
                                                        std::int64_t btime);

// 解析 /proc/<pid>/stat 的 starttime（最后一个 ')' 之后第 20 个字段）。
bool parse_starttime_from_stat(std::string_view line, std::uint64_t& starttime);

}  // namespace pidofx::core
