#include "started.hpp"

#include <cstdint>
#include <cstdio>
#include <ctime>
#include <sstream>
#include <string>

namespace pidofx::core {

std::string format_unix_utc_rfc3339(std::int64_t unix_sec) {
    if (unix_sec < 0) {
        return {};
    }
    std::time_t t = static_cast<std::time_t>(unix_sec);
    std::tm tm{};
#ifdef _WIN32
    if (gmtime_s(&tm, &t) != 0) {
        return {};
    }
#else
    if (gmtime_r(&t, &tm) == nullptr) {
        return {};
    }
#endif
    char buf[32];
    const int n = std::snprintf(buf, sizeof(buf), "%04d-%02d-%02dT%02d:%02d:%02dZ", tm.tm_year + 1900, tm.tm_mon + 1,
                                tm.tm_mday, tm.tm_hour, tm.tm_min, tm.tm_sec);
    if (n != 20) {
        return {};
    }
    return std::string(buf, 20);
}

std::optional<std::int64_t> filetime_100ns_to_unix_sec(std::uint64_t ft_100ns) {
    constexpr std::uint64_t kUnixEpochFt = 116444736000000000ULL;
    if (ft_100ns < kUnixEpochFt) {
        return std::nullopt;
    }
    return static_cast<std::int64_t>((ft_100ns - kUnixEpochFt) / 10000000ULL);
}

std::optional<std::int64_t> linux_starttime_to_unix_sec(std::uint64_t starttime_ticks, long clk_tck,
                                                        std::int64_t btime) {
    if (clk_tck <= 0) {
        return std::nullopt;
    }
    const auto hz = static_cast<std::uint64_t>(clk_tck);
    const std::int64_t extra = static_cast<std::int64_t>(starttime_ticks / hz);
    return btime + extra;
}

bool parse_starttime_from_stat(std::string_view line, std::uint64_t& starttime) {
    const auto rparen = line.rfind(')');
    if (rparen == std::string_view::npos || rparen + 2 >= line.size()) {
        return false;
    }
    std::istringstream iss{std::string(line.substr(rparen + 2))};
    std::string state;
    if (!(iss >> state)) {
        return false;
    }
    // state 之后：ppid … itrealvalue（18 个字段），再是 starttime。
    for (int i = 0; i < 18; ++i) {
        std::string skip;
        if (!(iss >> skip)) {
            return false;
        }
    }
    unsigned long long ticks = 0;
    if (!(iss >> ticks)) {
        return false;
    }
    starttime = static_cast<std::uint64_t>(ticks);
    return true;
}

}  // namespace pidofx::core
