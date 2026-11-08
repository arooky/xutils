#include "core/event.hpp"
#include "core/snapshot.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <filesystem>
#include <string>

namespace {

watchfile::core::SnapshotNode file_node(std::uintmax_t size, int sec, bool with_id = false, std::uint64_t index = 1) {
    watchfile::core::SnapshotNode node;
    node.kind = watchfile::core::NodeKind::File;
    node.size = size;
    node.mtime = std::filesystem::file_time_type{} + std::chrono::seconds(sec);
    if (with_id) {
        node.id.present = true;
        node.id.volume = 7;
        node.id.index = index;
    }
    return node;
}

watchfile::core::SnapshotNode dir_node() {
    watchfile::core::SnapshotNode node;
    node.kind = watchfile::core::NodeKind::Directory;
    node.size = 4096;
    node.mtime = std::filesystem::file_time_type{} + std::chrono::seconds(3);
    node.id.present = true;
    node.id.volume = 7;
    node.id.index = 99;
    return node;
}

}  // namespace

TEST_CASE("快照差异：新增、删除、大小或 mtime、文件 ID") {
    using watchfile::core::EventKind;
    using watchfile::core::Snapshot;
    using watchfile::core::diff_snapshots;

    Snapshot prev;
    prev.emplace("a.txt", file_node(1, 10, true, 1));
    Snapshot created_only;
    created_only.emplace("a.txt", file_node(1, 10, true, 1));
    const auto added = diff_snapshots({}, created_only);
    REQUIRE(added.size() == 1);
    CHECK(added[0].kind == EventKind::Created);
    CHECK(added[0].path == "a.txt");
    CHECK_FALSE(added[0].old_path.has_value());

    const auto removed = diff_snapshots(prev, {});
    REQUIRE(removed.size() == 1);
    CHECK(removed[0].kind == EventKind::Deleted);
    CHECK(removed[0].path == "a.txt");

    Snapshot bigger = prev;
    bigger["a.txt"] = file_node(2, 10, true, 1);
    const auto by_size = diff_snapshots(prev, bigger);
    REQUIRE(by_size.size() == 1);
    CHECK(by_size[0].kind == EventKind::Modified);
    CHECK(by_size[0].path == "a.txt");

    Snapshot newer = prev;
    newer["a.txt"] = file_node(1, 11, true, 1);
    const auto by_mtime = diff_snapshots(prev, newer);
    REQUIRE(by_mtime.size() == 1);
    CHECK(by_mtime[0].kind == EventKind::Modified);

    Snapshot replaced = prev;
    replaced["a.txt"] = file_node(1, 10, true, 2);
    const auto by_id = diff_snapshots(prev, replaced);
    REQUIRE(by_id.size() == 1);
    CHECK(by_id[0].kind == EventKind::Modified);

    Snapshot same = prev;
    CHECK(diff_snapshots(prev, same).empty());

    Snapshot dir_prev;
    dir_prev.emplace("sub", dir_node());
    Snapshot dir_next = dir_prev;
    dir_next["sub"].size = 1;
    dir_next["sub"].mtime = std::filesystem::file_time_type{} + std::chrono::seconds(80);
    dir_next["sub"].id.index = 100;
    CHECK(diff_snapshots(dir_prev, dir_next).empty());
}

TEST_CASE("快照差异：类型变化是 modified，重命名是 deleted + created") {
    using watchfile::core::EventKind;
    using watchfile::core::Snapshot;
    using watchfile::core::diff_snapshots;

    Snapshot file_at;
    file_at.emplace("item", file_node(4, 1, true, 5));
    Snapshot dir_at;
    dir_at.emplace("item", dir_node());
    const auto to_dir = diff_snapshots(file_at, dir_at);
    REQUIRE(to_dir.size() == 1);
    CHECK(to_dir[0].kind == EventKind::Modified);
    CHECK(to_dir[0].path == "item");
    CHECK_FALSE(to_dir[0].old_path.has_value());

    const auto to_file = diff_snapshots(dir_at, file_at);
    REQUIRE(to_file.size() == 1);
    CHECK(to_file[0].kind == EventKind::Modified);

    Snapshot before;
    before.emplace("old.txt", file_node(8, 2, true, 42));
    Snapshot after;
    after.emplace("new.txt", file_node(8, 2, true, 42));
    const auto renamed = diff_snapshots(before, after);
    REQUIRE(renamed.size() == 2);
    CHECK(renamed[0].kind == EventKind::Deleted);
    CHECK(renamed[0].path == "old.txt");
    CHECK(renamed[1].kind == EventKind::Created);
    CHECK(renamed[1].path == "new.txt");
    CHECK_FALSE(renamed[0].old_path.has_value());
    CHECK_FALSE(renamed[1].old_path.has_value());
}

TEST_CASE("快照差异：排除目录连同子孙被剪枝") {
    using watchfile::core::EventKind;
    using watchfile::core::NodeKind;
    using watchfile::core::Snapshot;
    using watchfile::core::diff_snapshots;
    using watchfile::core::prune_snapshot;

    Snapshot full;
    full.emplace("keep.txt", file_node(1, 1));
    full.emplace("vendor", dir_node());
    full.emplace("vendor/secret.txt", file_node(3, 1));
    full.emplace("sub", dir_node());
    full.emplace("sub/vendor", dir_node());
    full.emplace("sub/vendor/hidden.txt", file_node(4, 1));
    full.emplace("sub/stay.txt", file_node(2, 1));
    full.emplace("vendorish.txt", file_node(5, 1));

    const auto pruned = prune_snapshot(full, {"vendor"});
    CHECK(pruned.contains("keep.txt"));
    CHECK(pruned.contains("sub"));
    CHECK(pruned.contains("sub/stay.txt"));
    CHECK(pruned.contains("vendorish.txt"));
    CHECK_FALSE(pruned.contains("vendor"));
    CHECK_FALSE(pruned.contains("vendor/secret.txt"));
    CHECK_FALSE(pruned.contains("sub/vendor"));
    CHECK_FALSE(pruned.contains("sub/vendor/hidden.txt"));
    CHECK(pruned.at("sub").kind == NodeKind::Directory);

    Snapshot prev;
    prev.emplace("keep.txt", file_node(1, 1));
    const auto events = diff_snapshots(prev, pruned);
    REQUIRE(events.size() == 3);
    CHECK(events[0].kind == EventKind::Created);
    CHECK(events[0].path == "sub");
    CHECK(events[1].path == "sub/stay.txt");
    CHECK(events[2].path == "vendorish.txt");
    bool saw_vendor = false;
    for (const auto& ev : events) {
        if (ev.path == "vendor" || ev.path.starts_with("vendor/") || ev.path.find("/vendor") != std::string::npos) {
            saw_vendor = true;
        }
    }
    CHECK_FALSE(saw_vendor);
}
