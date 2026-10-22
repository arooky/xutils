#include "core/glob.hpp"

#include <doctest/doctest.h>

#include <string>
#include <vector>

TEST_CASE("norm_sep 把反斜杠归一为斜杠") {
    CHECK(hashx::core::norm_sep(R"(nested\foo.bin)") == "nested/foo.bin");
    CHECK(hashx::core::norm_sep("nested/foo.bin") == "nested/foo.bin");
}

TEST_CASE("path_match：* 不跨斜杠") {
    const auto a = hashx::core::path_match("a/*/c", "a/b/c");
    CHECK_FALSE(a.bad_pattern);
    CHECK(a.matched);

    const auto b = hashx::core::path_match("a/*/c", "a/b/d/c");
    CHECK_FALSE(b.bad_pattern);
    CHECK_FALSE(b.matched);

    const auto c = hashx::core::path_match("*.bin", "nested/foo.bin");
    CHECK_FALSE(c.bad_pattern);
    CHECK_FALSE(c.matched);
}

TEST_CASE("path_excluded：*.bin 命中裸名与任意深度") {
    const std::vector<std::string> pat{"*.bin"};
    CHECK(hashx::core::path_excluded("foo.bin", pat));
    CHECK(hashx::core::path_excluded("nested/foo.bin", pat));
    CHECK(hashx::core::path_excluded(R"(nested\foo.bin)", pat));
    CHECK_FALSE(hashx::core::path_excluded("keep.txt", pat));
}

TEST_CASE("path_excluded：大小写敏感") {
    const std::vector<std::string> pat{"*.BIN"};
    CHECK_FALSE(hashx::core::path_excluded("foo.bin", pat));
    CHECK(hashx::core::path_excluded("foo.BIN", pat));
}

TEST_CASE("validate_exclude_pattern：空与非法") {
    CHECK_FALSE(hashx::core::validate_exclude_pattern("").empty());
    CHECK_FALSE(hashx::core::validate_exclude_pattern("[").empty());
    CHECK(hashx::core::validate_exclude_pattern("*.bin").empty());
    CHECK(hashx::core::validate_exclude_pattern("build").empty());
}

TEST_CASE("path_excluded：多 pattern OR 与扫描根") {
    const std::vector<std::string> pat{"*.bin", "build"};
    CHECK(hashx::core::path_excluded("foo.bin", pat));
    CHECK(hashx::core::path_excluded("build", pat));
    CHECK(hashx::core::path_excluded("nested/build", pat));
    CHECK_FALSE(hashx::core::path_excluded("keep.txt", pat));
    CHECK_FALSE(hashx::core::path_excluded("", pat));
    CHECK_FALSE(hashx::core::path_excluded(".", pat));
}

TEST_CASE("path_excluded：缺省不排除") {
    CHECK_FALSE(hashx::core::path_excluded("foo.bin", {}));
}
