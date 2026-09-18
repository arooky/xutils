#include "core/glob.hpp"

#include <doctest/doctest.h>

#include <optional>
#include <string>
#include <vector>

TEST_CASE("norm_sep 把反斜杠归一为斜杠") {
    CHECK(watchfile::core::norm_sep(R"(nested\foo.tmp)") == "nested/foo.tmp");
    CHECK(watchfile::core::norm_sep("nested/foo.tmp") == "nested/foo.tmp");
}

TEST_CASE("path_match：* 不跨斜杠") {
    const auto a = watchfile::core::path_match("a/*/c", "a/b/c");
    CHECK_FALSE(a.bad_pattern);
    CHECK(a.matched);

    const auto b = watchfile::core::path_match("a/*/c", "a/b/d/c");
    CHECK_FALSE(b.bad_pattern);
    CHECK_FALSE(b.matched);

    const auto c = watchfile::core::path_match("*.tmp", "nested/foo.tmp");
    CHECK_FALSE(c.bad_pattern);
    CHECK_FALSE(c.matched);
}

TEST_CASE("event_excluded：*.tmp 命中裸名与任意深度") {
    const std::vector<std::string> pat{"*.tmp"};
    CHECK(watchfile::core::event_excluded("foo.tmp", std::nullopt, pat));
    CHECK(watchfile::core::event_excluded("nested/foo.tmp", std::nullopt, pat));
    CHECK(watchfile::core::event_excluded(R"(nested\foo.tmp)", std::nullopt, pat));
    CHECK_FALSE(watchfile::core::event_excluded("keep.txt", std::nullopt, pat));
}

TEST_CASE("event_excluded：大小写敏感") {
    const std::vector<std::string> pat{"*.TMP"};
    CHECK_FALSE(watchfile::core::event_excluded("foo.tmp", std::nullopt, pat));
    CHECK(watchfile::core::event_excluded("foo.TMP", std::nullopt, pat));
}

TEST_CASE("validate_exclude_pattern：空与非法") {
    CHECK_FALSE(watchfile::core::validate_exclude_pattern("").empty());
    CHECK_FALSE(watchfile::core::validate_exclude_pattern("[").empty());
    CHECK(watchfile::core::validate_exclude_pattern("*.tmp").empty());
    CHECK(watchfile::core::validate_exclude_pattern("build").empty());
}

TEST_CASE("event_excluded：多 pattern OR") {
    const std::vector<std::string> pat{"*.tmp", "build"};
    CHECK(watchfile::core::event_excluded("foo.tmp", std::nullopt, pat));
    CHECK(watchfile::core::event_excluded("build", std::nullopt, pat));
    CHECK(watchfile::core::event_excluded("nested/build", std::nullopt, pat));
    CHECK_FALSE(watchfile::core::event_excluded("keep.txt", std::nullopt, pat));
}

TEST_CASE("event_excluded：renamed 一侧命中即排除") {
    const std::vector<std::string> pat{"*.tmp"};
    CHECK(watchfile::core::event_excluded("keep.txt", std::optional<std::string>{"noise.tmp"}, pat));
    CHECK(watchfile::core::event_excluded("noise.tmp", std::optional<std::string>{"keep.txt"}, pat));
    CHECK_FALSE(watchfile::core::event_excluded("keep.txt", std::optional<std::string>{"old.txt"}, pat));
}

TEST_CASE("event_excluded：缺省不排除") {
    CHECK_FALSE(watchfile::core::event_excluded("foo.tmp", std::nullopt, {}));
}
