#include "core/duration.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <string>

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

TEST_CASE("parse_duration 各单位恰好可表示与超界") {
    const auto max_ms =
        static_cast<unsigned long long>(std::chrono::milliseconds::max().count());

    auto exact_ms = proctree::core::parse_duration(std::to_string(max_ms) + "ms");
    REQUIRE(exact_ms.value);
    CHECK(exact_ms.value->count() == std::chrono::milliseconds::max().count());
    CHECK_FALSE(proctree::core::parse_duration(std::to_string(max_ms + 1) + "ms").value);

    const auto max_s = max_ms / 1000ULL;
    auto exact_s = proctree::core::parse_duration(std::to_string(max_s) + "s");
    REQUIRE(exact_s.value);
    CHECK(static_cast<unsigned long long>(exact_s.value->count()) == max_s * 1000ULL);
    CHECK_FALSE(proctree::core::parse_duration(std::to_string(max_s + 1) + "s").value);

    const auto max_m = max_ms / 60000ULL;
    auto exact_m = proctree::core::parse_duration(std::to_string(max_m) + "m");
    REQUIRE(exact_m.value);
    CHECK(static_cast<unsigned long long>(exact_m.value->count()) == max_m * 60000ULL);
    CHECK_FALSE(proctree::core::parse_duration(std::to_string(max_m + 1) + "m").value);

    // 位数超出 unsigned long long，不得靠截断后换算成功。
    CHECK_FALSE(proctree::core::parse_duration(std::string(40, '9') + "ms").value);
    CHECK_FALSE(proctree::core::parse_duration(std::string(40, '9') + "s").value);
    CHECK_FALSE(proctree::core::parse_duration(std::string(40, '9') + "m").value);
}
