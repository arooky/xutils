#include "core/duration.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <limits>
#include <string>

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

    auto f = watchfile::core::parse_duration("0s");
    REQUIRE(f.value);
    CHECK(f.value->count() == 0);

    auto g = watchfile::core::parse_duration("0m");
    REQUIRE(g.value);
    CHECK(g.value->count() == 0);
}

namespace {

using Rep = std::chrono::milliseconds::rep;

unsigned long long rep_limit() {
    return static_cast<unsigned long long>(std::numeric_limits<Rep>::max());
}

}  // namespace

TEST_CASE("剩余等待只扣除已过去的整毫秒，最大时长不会变成立即超时") {
    using namespace std::chrono_literals;
    using watchfile::core::remaining_wait;
    const auto limit = std::chrono::milliseconds::max();
    CHECK(remaining_wait(0ms, 0ms).count() == 0);
    CHECK(remaining_wait(1ms, 999us).count() == 1);
    CHECK(remaining_wait(10ms, 9999us).count() == 1);
    CHECK(remaining_wait(10ms, 10ms).count() == 0);
    CHECK(remaining_wait(10ms, 11ms).count() == 0);
    CHECK(remaining_wait(limit, 0ms).count() == limit.count());
    CHECK(remaining_wait(limit, 3ms).count() == limit.count() - 3);
}

TEST_CASE("等待分段避开 Linux 负值和 Windows INFINITE，分段结束仍可继续等待") {
    using namespace std::chrono_literals;
    using watchfile::core::remaining_wait;
    using watchfile::core::wait_slice_ms;
    constexpr int cap = std::numeric_limits<int>::max();
    const auto chunk = std::chrono::milliseconds{cap};
    CHECK(wait_slice_ms(0ms) == 0);
    CHECK(wait_slice_ms(chunk - 1ms) == cap - 1);
    CHECK(wait_slice_ms(chunk) == cap);
    CHECK(wait_slice_ms(chunk + 1ms) == cap);
    CHECK(wait_slice_ms(4294967294ms) == cap);
    CHECK(wait_slice_ms(4294967295ms) == cap);
    CHECK(wait_slice_ms(4294967296ms) == cap);
    CHECK(wait_slice_ms(std::chrono::milliseconds::max()) == cap);
    CHECK(wait_slice_ms(remaining_wait(chunk + 1ms, chunk)) == 1);
    CHECK(wait_slice_ms(remaining_wait(4294967295ms, chunk * 2)) == 1);
    CHECK(wait_slice_ms(remaining_wait(4294967295ms, chunk * 2 + 1ms)) == 0);
}

TEST_CASE("parse_duration 各单位恰好可表示") {
    const auto limit = rep_limit();

    const auto ms = watchfile::core::parse_duration(std::to_string(limit) + "ms");
    REQUIRE(ms.value);
    CHECK(ms.error.empty());
    CHECK(ms.value->count() == static_cast<Rep>(limit));

    const auto max_s = limit / 1000ULL;
    const auto sec = watchfile::core::parse_duration(std::to_string(max_s) + "s");
    REQUIRE(sec.value);
    CHECK(sec.error.empty());
    CHECK(sec.value->count() == static_cast<Rep>(max_s * 1000ULL));

    const auto max_m = limit / 60000ULL;
    const auto minute = watchfile::core::parse_duration(std::to_string(max_m) + "m");
    REQUIRE(minute.value);
    CHECK(minute.error.empty());
    CHECK(minute.value->count() == static_cast<Rep>(max_m * 60000ULL));
}

TEST_CASE("parse_duration 超过一单位") {
    const auto limit = rep_limit();
    const auto over_ms = watchfile::core::parse_duration(std::to_string(limit + 1ULL) + "ms");
    CHECK_FALSE(over_ms.value);
    CHECK_FALSE(over_ms.error.empty());

    const auto over_s = watchfile::core::parse_duration(std::to_string(limit / 1000ULL + 1ULL) + "s");
    CHECK_FALSE(over_s.value);
    CHECK_FALSE(over_s.error.empty());

    const auto over_m = watchfile::core::parse_duration(std::to_string(limit / 60000ULL + 1ULL) + "m");
    CHECK_FALSE(over_m.value);
    CHECK_FALSE(over_m.error.empty());
}

TEST_CASE("parse_duration 超长数字") {
    const std::string huge(40, '9');
    for (const char* unit : {"ms", "s", "m"}) {
        const auto parsed = watchfile::core::parse_duration(huge + unit);
        CHECK_FALSE(parsed.value);
        CHECK_FALSE(parsed.error.empty());
    }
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
