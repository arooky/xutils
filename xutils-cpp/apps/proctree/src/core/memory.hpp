#pragma once

#include <cstdint>
#include <optional>

namespace proctree::core {

// 驻留页 × 页大小 → 字节。page_size<=0 或乘积超过 uint64_t 返回 nullopt。
std::optional<std::uint64_t> rss_pages_to_bytes(std::uint64_t resident_pages, long page_size);

}  // namespace proctree::core
