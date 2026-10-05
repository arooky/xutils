#include "memory.hpp"

#include <limits>
#include <sstream>
#include <string>

namespace pidofx::core {

std::optional<std::uint64_t> parse_statm_resident_pages(std::string_view line) {
    std::istringstream iss{std::string(line)};
    unsigned long long size = 0;
    unsigned long long resident = 0;
    if (!(iss >> size >> resident)) {
        return std::nullopt;
    }
    return static_cast<std::uint64_t>(resident);
}

std::optional<std::uint64_t> rss_pages_to_bytes(std::uint64_t resident_pages, long page_size) {
    if (page_size <= 0) {
        return std::nullopt;
    }
    const auto page_bytes = static_cast<std::uint64_t>(page_size);
    // 先比较再乘，避免 resident_pages × page_size 在 uint64_t 上无符号回绕。
    if (resident_pages != 0 &&
        page_bytes > std::numeric_limits<std::uint64_t>::max() / resident_pages) {
        return std::nullopt;
    }
    return resident_pages * page_bytes;
}

}  // namespace pidofx::core
