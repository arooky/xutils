#include "core/show.hpp"

#include <doctest/doctest.h>

using proctree::core::ParseShowResult;
using proctree::core::ShowColumn;
using proctree::core::parse_show;

TEST_CASE("parse_show 合法列并去空白去重") {
    const ParseShowResult r = parse_show("path, memory, user,path");
    REQUIRE(r.ok);
    REQUIRE(r.columns.size() == 3);
    CHECK(r.columns[0] == ShowColumn::Path);
    CHECK(r.columns[1] == ShowColumn::Memory);
    CHECK(r.columns[2] == ShowColumn::User);
}

TEST_CASE("parse_show 非法列名失败") {
    const ParseShowResult r = parse_show("cpu");
    CHECK_FALSE(r.ok);
    CHECK(r.error.find("cpu") != std::string::npos);
    CHECK(r.columns.empty());
}

TEST_CASE("parse_show 空段与空参数失败") {
    CHECK_FALSE(parse_show("").ok);
    CHECK_FALSE(parse_show("  ").ok);
    CHECK_FALSE(parse_show("path,").ok);
    CHECK_FALSE(parse_show(",path").ok);
    CHECK_FALSE(parse_show("path,,memory").ok);
}

TEST_CASE("parse_show 大小写敏感 PATH 非法") {
    const ParseShowResult r = parse_show("PATH");
    CHECK_FALSE(r.ok);
}
