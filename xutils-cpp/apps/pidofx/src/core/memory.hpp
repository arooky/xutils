#pragma once

#include <cstdint>
#include <optional>
#include <string_view>

namespace pidofx::core {

// 解析 /proc/<pid>/statm 第二字段（驻留页）。缺字段返回 nullopt。
std::optional<std::uint64_t> parse_statm_resident_pages(std::string_view line);

// 驻留页 × 页大小 → 字节。page_size<=0 或乘积超过 uint64_t 返回 nullopt。
std::optional<std::uint64_t> rss_pages_to_bytes(std::uint64_t resident_pages, long page_size);

}  // namespace pidofx::core
