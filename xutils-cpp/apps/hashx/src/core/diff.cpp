#include "diff.hpp"

#include <algorithm>
#include <string>
#include <string_view>
#include <unordered_map>
#include <unordered_set>
#include <utility>
#include <vector>

namespace hashx::core {
namespace {

bool utf8_less(std::string_view a, std::string_view b) {
    return std::lexicographical_compare(a.begin(), a.end(), b.begin(), b.end(),
                                        [](unsigned char x, unsigned char y) { return x < y; });
}

bool is_fail_fast(int code) {
    return code == kExitInvalid || code == kExitNotFound || code == kExitPermission;
}

}  // namespace

void sort_tree_diff(TreeDiff& diff) {
    sort_rel_paths(diff.added);
    sort_rel_paths(diff.removed);
    diff.changed.sort_by_path();
}

TreeDiff diff_trees(std::string_view left_utf8, std::string_view right_utf8, Algorithm algorithm,
                    std::span<const std::string> exclude, const ProgressCallback& callback) {
    TreeDiff out;
    out.left = std::string(left_utf8);
    out.right = std::string(right_utf8);

    if (left_utf8.empty() || right_utf8.empty()) {
        out.exit_code = kExitInvalid;
        out.top_code = "invalid_input";
        out.top_message = "路径为空";
        return out;
    }

    ManifestWalk left_walk;
    ManifestWalk right_walk;
    if (callback) {
        auto left_plan = prepare_manifest(left_utf8, false, exclude, true);
        if (is_fail_fast(left_plan.report.exit_code)) {
            out.exit_code = left_plan.report.exit_code;
            out.top_code = left_plan.report.top_code;
            out.top_message = left_plan.report.top_message;
            return out;
        }
        auto right_plan = prepare_manifest(right_utf8, false, exclude, true);
        auto total = left_plan.total_bytes;
        add_total(total, right_plan.total_bytes);
        ProgressTracker progress(callback, left_plan.inputs.size() + right_plan.inputs.size(), total);
        left_walk = hash_manifest(std::move(left_plan), algorithm, progress);
        if (!is_fail_fast(left_walk.exit_code)) {
            right_walk = hash_manifest(std::move(right_plan), algorithm, progress);
        }
    } else {
        left_walk = walk_manifest(left_utf8, algorithm, false, exclude);
    }
    if (is_fail_fast(left_walk.exit_code)) {
        out.exit_code = left_walk.exit_code;
        out.top_code = left_walk.top_code;
        out.top_message = left_walk.top_message;
        return out;
    }

    if (!callback) {
        right_walk = walk_manifest(right_utf8, algorithm, false, exclude);
    }
    if (is_fail_fast(right_walk.exit_code)) {
        out.exit_code = right_walk.exit_code;
        out.top_code = right_walk.top_code;
        out.top_message = right_walk.top_message;
        return out;
    }

    out.errors = left_walk.errors;
    out.errors.insert(out.errors.end(), right_walk.errors.begin(), right_walk.errors.end());

    DiskRows<std::string> skipped;
    for (const auto& error : out.errors) skipped.push_back(error.path);
    // 两侧已有稳定排序，归并只保留当前两项；不再建立整表内存哈希索引。
    auto left = left_walk.files.begin(), right = right_walk.files.begin();
    const auto end_left = left_walk.files.end(), end_right = right_walk.files.end();
    while (left != end_left || right != end_right) {
        if (left != end_left && skipped.contains(left->path)) { ++left; continue; }
        if (right != end_right && skipped.contains(right->path)) { ++right; continue; }
        if (right == end_right || (left != end_left && utf8_less(left->path, right->path))) {
            out.removed.push_back(left->path); ++left;
        } else if (left == end_left || utf8_less(right->path, left->path)) {
            out.added.push_back(right->path); ++right;
        } else {
            if (left->hash != right->hash) out.changed.push_back({left->path, left->hash, right->hash});
            ++left; ++right;
        }
    }
    sort_tree_diff(out);

    const bool differ = !out.added.empty() || !out.removed.empty() || !out.changed.empty();
    if (differ) {
        out.exit_code = kExitNo;
        out.top_code = "not_equal";
        out.top_message = "两棵树内容不一致";
        return out;
    }
    if (!out.errors.empty() || left_walk.exit_code == kExitNo || right_walk.exit_code == kExitNo) {
        out.exit_code = kExitNo;
        out.top_code = "partial_failure";
        out.top_message = "存在被跳过的子项";
        return out;
    }
    out.exit_code = kExitOk;
    return out;
}

}  // namespace hashx::core
