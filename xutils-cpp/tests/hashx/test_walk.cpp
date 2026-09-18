#include "core/walk.hpp"

#include <doctest/doctest.h>

#include <string>
#include <vector>

TEST_CASE("manifest 路径按 UTF-8 字节序排序") {
    using hashx::core::ManifestFile;
    std::vector<ManifestFile> files{{"b/z", 1, "aa"}, {"a/x", 1, "bb"}, {"a/y", 1, "cc"}};
    hashx::core::sort_manifest_files(files);
    REQUIRE(files.size() == 3);
    CHECK(files[0].path == "a/x");
    CHECK(files[1].path == "a/y");
    CHECK(files[2].path == "b/z");
}

TEST_CASE("相对路径按 UTF-8 字节序排序") {
    std::vector<std::string> paths{"b/z", "a/x", "a/y"};
    hashx::core::sort_rel_paths(paths);
    REQUIRE(paths.size() == 3);
    CHECK(paths[0] == "a/x");
    CHECK(paths[1] == "a/y");
    CHECK(paths[2] == "b/z");
}
