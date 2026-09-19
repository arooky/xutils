#include "core/diff.hpp"
#include "core/duplicates.hpp"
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

TEST_CASE("duplicates 组按 hash、组内路径按 UTF-8 字节序") {
    using hashx::core::DuplicateGroup;
    std::vector<DuplicateGroup> groups{{"bb", {"z", "a"}}, {"aa", {"c", "b"}}};
    hashx::core::sort_duplicate_groups(groups);
    REQUIRE(groups.size() == 2);
    CHECK(groups[0].hash == "aa");
    CHECK(groups[0].paths[0] == "b");
    CHECK(groups[0].paths[1] == "c");
    CHECK(groups[1].hash == "bb");
    CHECK(groups[1].paths[0] == "a");
    CHECK(groups[1].paths[1] == "z");
}

TEST_CASE("diff 三类路径按 UTF-8 字节序") {
    using hashx::core::TreeDiff;
    TreeDiff d;
    d.added = {"b/z", "a/x"};
    d.removed = {"m", "c"};
    d.changed = {{"z", "11", "22"}, {"a", "aa", "bb"}};
    hashx::core::sort_tree_diff(d);
    REQUIRE(d.added.size() == 2);
    CHECK(d.added[0] == "a/x");
    CHECK(d.added[1] == "b/z");
    CHECK(d.removed[0] == "c");
    CHECK(d.removed[1] == "m");
    REQUIRE(d.changed.size() == 2);
    CHECK(d.changed[0].path == "a");
    CHECK(d.changed[1].path == "z");
}
