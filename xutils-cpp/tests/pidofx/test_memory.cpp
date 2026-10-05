#include "core/memory.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <limits>
#include <string>

using pidofx::core::parse_statm_resident_pages;
using pidofx::core::rss_pages_to_bytes;

TEST_CASE("parse_statm_resident_pages 取第二字段") {
    const auto pages = parse_statm_resident_pages("123 45 6 1 0 7 8");
    REQUIRE(pages.has_value());
    CHECK(*pages == 45);
    CHECK_FALSE(parse_statm_resident_pages("").has_value());
    CHECK_FALSE(parse_statm_resident_pages("only-one").has_value());
}

TEST_CASE("rss_pages_to_bytes 注入页大小") {
    const auto bytes = rss_pages_to_bytes(45, 4096);
    REQUIRE(bytes.has_value());
    CHECK(*bytes == 184320);
    CHECK_FALSE(rss_pages_to_bytes(1, 0).has_value());
    CHECK_FALSE(rss_pages_to_bytes(1, -1).has_value());
    const auto zero = rss_pages_to_bytes(0, 4096);
    REQUIRE(zero.has_value());
    CHECK(*zero == 0);
}

TEST_CASE("rss_pages_to_bytes 拒绝无符号回绕") {
    constexpr auto kMax = std::numeric_limits<std::uint64_t>::max();
    constexpr long kPage = 4096;
    const auto max_pages = kMax / static_cast<std::uint64_t>(kPage);

    const auto exact = rss_pages_to_bytes(max_pages, kPage);
    REQUIRE(exact.has_value());
    CHECK(*exact == max_pages * static_cast<std::uint64_t>(kPage));

    const auto full = rss_pages_to_bytes(kMax, 1);
    REQUIRE(full.has_value());
    CHECK(*full == kMax);

    CHECK_FALSE(rss_pages_to_bytes(max_pages + 1, kPage).has_value());
    CHECK_FALSE(rss_pages_to_bytes(kMax, 2).has_value());
}
