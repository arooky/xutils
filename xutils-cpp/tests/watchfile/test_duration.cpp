#include "core/duration.hpp"

#include <doctest/doctest.h>

TEST_CASE("parse_duration 合法值") {
    auto a = watchfile::core::parse_duration("300ms");
    REQUIRE(a.value);
    CHECK(a.value->count() == 300);

    auto b = watchfile::core::parse_duration("2s");
    REQUIRE(b.value);
    CHECK(b.value->count() == 2000);

    auto c = watchfile::core::parse_duration("1m");
    REQUIRE(c.value);
    CHECK(c.value->count() == 60000);

    auto d = watchfile::core::parse_duration("0");
    REQUIRE(d.value);
    CHECK(d.value->count() == 0);

    auto e = watchfile::core::parse_duration("0ms");
    REQUIRE(e.value);
    CHECK(e.value->count() == 0);
}

TEST_CASE("parse_duration 非法值") {
    CHECK_FALSE(watchfile::core::parse_duration("").value);
    CHECK_FALSE(watchfile::core::parse_duration("-1ms").value);
    CHECK_FALSE(watchfile::core::parse_duration("abc").value);
    CHECK_FALSE(watchfile::core::parse_duration("1.5s").value);
    CHECK_FALSE(watchfile::core::parse_duration("1m30s").value);
    CHECK_FALSE(watchfile::core::parse_duration("10").value);
    CHECK_FALSE(watchfile::core::parse_duration("2h").value);
}
