#include "core/started.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <string>

using pidofx::core::filetime_100ns_to_unix_sec;
using pidofx::core::format_unix_utc_rfc3339;
using pidofx::core::linux_starttime_to_unix_sec;
using pidofx::core::parse_starttime_from_stat;

TEST_CASE("format_unix_utc_rfc3339 纪元为零") {
    CHECK(format_unix_utc_rfc3339(0) == "1970-01-01T00:00:00Z");
    CHECK(format_unix_utc_rfc3339(1) == "1970-01-01T00:00:01Z");
    CHECK(format_unix_utc_rfc3339(-1).empty());
}

TEST_CASE("filetime_100ns_to_unix_sec 纪元与早于 1970") {
    constexpr std::uint64_t kUnixEpochFt = 116444736000000000ULL;
    const auto zero = filetime_100ns_to_unix_sec(kUnixEpochFt);
    REQUIRE(zero.has_value());
    CHECK(*zero == 0);
    CHECK_FALSE(filetime_100ns_to_unix_sec(kUnixEpochFt - 1).has_value());
    const auto one = filetime_100ns_to_unix_sec(kUnixEpochFt + 10000000ULL);
    REQUIRE(one.has_value());
    CHECK(*one == 1);
}

TEST_CASE("linux_starttime_to_unix_sec 注入 btime 与 HZ") {
    const auto t = linux_starttime_to_unix_sec(250, 100, 1'700'000'000);
    REQUIRE(t.has_value());
    CHECK(*t == 1'700'000'002);
    CHECK_FALSE(linux_starttime_to_unix_sec(100, 0, 1).has_value());
    CHECK_FALSE(linux_starttime_to_unix_sec(100, -1, 1).has_value());
}

TEST_CASE("parse_starttime_from_stat 括号内可含空格") {
    const std::string line =
        "123 (my proc) S 1 123 123 0 -1 4194304 0 0 0 0 0 0 0 0 20 0 1 0 99999 4096 0";
    std::uint64_t ticks = 0;
    REQUIRE(parse_starttime_from_stat(line, ticks));
    CHECK(ticks == 99999);
    CHECK_FALSE(parse_starttime_from_stat("broken", ticks));
}
