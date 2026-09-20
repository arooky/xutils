#include "core/memory.hpp"

#include <doctest/doctest.h>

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
