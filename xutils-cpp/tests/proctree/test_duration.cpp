#include "core/duration.hpp"

#include <doctest/doctest.h>

TEST_CASE("parse_duration 合法值") {
    auto a = proctree::core::parse_duration("1s");
    REQUIRE(a.value);
    CHECK(a.value->count() == 1000);

    auto b = proctree::core::parse_duration("500ms");
    REQUIRE(b.value);
    CHECK(b.value->count() == 500);

    auto c = proctree::core::parse_duration("1m");
    REQUIRE(c.value);
    CHECK(c.value->count() == 60000);

    auto d = proctree::core::parse_duration("0");
    REQUIRE(d.value);
    CHECK(d.value->count() == 0);

    auto e = proctree::core::parse_duration("0ms");
    REQUIRE(e.value);
    CHECK(e.value->count() == 0);
}

TEST_CASE("parse_duration 非法值") {
    CHECK_FALSE(proctree::core::parse_duration("").value);
    CHECK_FALSE(proctree::core::parse_duration("-1ms").value);
    CHECK_FALSE(proctree::core::parse_duration("abc").value);
    CHECK_FALSE(proctree::core::parse_duration("1.5s").value);
    CHECK_FALSE(proctree::core::parse_duration("1m30s").value);
    CHECK_FALSE(proctree::core::parse_duration("10").value);
    CHECK_FALSE(proctree::core::parse_duration("2h").value);
}

TEST_CASE("interval 非正可被调用方拒绝") {
    auto z = proctree::core::parse_duration("0");
    REQUIRE(z.value);
    CHECK(z.value->count() <= 0);
    auto zms = proctree::core::parse_duration("0ms");
    REQUIRE(zms.value);
    CHECK(zms.value->count() <= 0);
}
