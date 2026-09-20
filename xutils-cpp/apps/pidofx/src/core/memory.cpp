#include "memory.hpp"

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
    return resident_pages * static_cast<std::uint64_t>(page_size);
}

}  // namespace pidofx::core
