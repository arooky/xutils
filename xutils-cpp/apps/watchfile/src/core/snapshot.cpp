#include "snapshot.hpp"

#include "glob.hpp"

#include <utility>

namespace watchfile::core {
namespace {

bool metadata_changed(const SnapshotNode& prev, const SnapshotNode& next) {
    if (prev.kind != next.kind) {
        return true;
    }
    // 目录的元数据会随子项变化，事件由子路径表达。
    if (prev.kind == NodeKind::Directory) {
        return false;
    }
    if (prev.size != next.size || prev.mtime != next.mtime) {
        return true;
    }
    if (prev.id.present && next.id.present) {
        return prev.id.volume != next.id.volume || prev.id.index != next.id.index;
    }
    return false;
}

bool under_directory(std::string_view path, std::string_view dir) {
    if (path.size() <= dir.size() || path[dir.size()] != '/') {
        return false;
    }
    return path.compare(0, dir.size(), dir) == 0;
}

}  // namespace

bool directory_excluded(std::string_view rel, const std::vector<std::string>& patterns) {
    return event_excluded(rel, std::nullopt, patterns);
}

Snapshot prune_snapshot(Snapshot snap, const std::vector<std::string>& patterns) {
    std::vector<std::string> roots;
    for (const auto& [path, node] : snap) {
        if (node.kind == NodeKind::Directory && directory_excluded(path, patterns)) {
            roots.push_back(path);
        }
    }
    if (roots.empty()) {
        return snap;
    }
    Snapshot kept;
    for (auto& [path, node] : snap) {
        bool drop = false;
        for (const auto& root : roots) {
            if (path == root || under_directory(path, root)) {
                drop = true;
                break;
            }
        }
        if (!drop) {
            kept.emplace(path, std::move(node));
        }
    }
    return kept;
}

std::vector<RawEvent> diff_snapshots(const Snapshot& prev, const Snapshot& next) {
    std::vector<RawEvent> deleted;
    std::vector<RawEvent> created;
    std::vector<RawEvent> modified;
    for (const auto& [path, node] : prev) {
        const auto it = next.find(path);
        if (it == next.end()) {
            deleted.push_back(RawEvent{EventKind::Deleted, path, std::nullopt});
        } else if (metadata_changed(node, it->second)) {
            modified.push_back(RawEvent{EventKind::Modified, path, std::nullopt});
        }
    }
    for (const auto& [path, node] : next) {
        (void)node;
        if (!prev.contains(path)) {
            created.push_back(RawEvent{EventKind::Created, path, std::nullopt});
        }
    }
    std::vector<RawEvent> out;
    out.reserve(deleted.size() + created.size() + modified.size());
    out.insert(out.end(), std::make_move_iterator(deleted.begin()), std::make_move_iterator(deleted.end()));
    out.insert(out.end(), std::make_move_iterator(created.begin()), std::make_move_iterator(created.end()));
    out.insert(out.end(), std::make_move_iterator(modified.begin()), std::make_move_iterator(modified.end()));
    return out;
}

}  // namespace watchfile::core
