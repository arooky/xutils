#include "walk.hpp"

#include "fsx.hpp"
#include "glob.hpp"
#include "hash_file.hpp"

#include <algorithm>
#include <filesystem>
#include <system_error>
#include <unordered_set>
#include <utility>
#include <vector>

namespace hashx::core {

void sort_manifest_files(std::vector<ManifestFile>& files) {
    std::sort(files.begin(), files.end(), [](const ManifestFile& a, const ManifestFile& b) {
        return std::lexicographical_compare(a.path.begin(), a.path.end(), b.path.begin(), b.path.end(),
                                            [](unsigned char x, unsigned char y) { return x < y; });
    });
}

void sort_rel_paths(std::vector<std::string>& paths) {
    std::sort(paths.begin(), paths.end(), [](const std::string& a, const std::string& b) {
        return std::lexicographical_compare(a.begin(), a.end(), b.begin(), b.end(),
                                            [](unsigned char x, unsigned char y) { return x < y; });
    });
}

namespace {

struct PendingDir {
    std::string path;
    std::unordered_set<std::string> ancestors;
};
auto row_fields(PendingDir& row) { return std::tie(row.path, row.ancestors); }

void add_file(ManifestWalk& out, std::string_view display_rel, std::string_view open_path, Algorithm algorithm,
              ProgressTracker& progress) {
    auto hashed = hash_file_path(open_path, algorithm, progress.begin(std::string(display_rel)));
    progress.finish();
    if (!hashed.ok) {
        if (hashed.exit_code == kExitPermission || hashed.exit_code == kExitNo) {
            out.errors.push_back(ManifestSkip{std::string(display_rel), hashed.error_code, hashed.error_message});
            out.exit_code = std::max(out.exit_code, kExitNo);
            return;
        }
        out.errors.push_back(ManifestSkip{std::string(display_rel), hashed.error_code, hashed.error_message});
        out.exit_code = std::max(out.exit_code, kExitNo);
        return;
    }
    ManifestFile f;
    f.path = std::string(display_rel);
    f.size = hashed.size.value_or(0);
    f.hash = hashed.hash.value_or("");
    out.files.push_back(std::move(f));
}

}  // namespace

ListedFiles list_regular_relpaths(std::string_view root_utf8, bool follow, std::span<const std::string> exclude,
                                  DiskRows<std::string>* directories, WalkPurpose purpose) {
    ListedFiles out;
    if (root_utf8.empty()) {
        out.exit_code = kExitInvalid;
        out.top_code = "invalid_input";
        out.top_message = "路径为空";
        return out;
    }

    const auto root_path = utf8_to_path(root_utf8);
    if (is_private_workspace(root_path)) return out;
    std::error_code ec;
    const auto lst = std::filesystem::symlink_status(root_path, ec);
    if (ec || !std::filesystem::exists(lst)) {
        const bool perm = ec == std::errc::permission_denied || ec == std::errc::operation_not_permitted;
        const bool missing = !ec || ec == std::errc::no_such_file_or_directory || ec == std::errc::not_a_directory;
        out.exit_code = perm ? kExitPermission : missing ? kExitNotFound : kExitNo;
        out.top_code = perm ? "permission_denied" : missing ? "not_found" : "io_error";
        out.top_message = (perm ? "权限不足：" : missing ? "路径不存在：" : "无法检查目录：") + std::string(root_utf8);
        return out;
    }

    // 重新检查本次实际枚举的根，避免预检之后目录被文件替换却报告扫描成功。
    if (!std::filesystem::is_directory(lst) && !is_directory_link(root_path)) {
        if (purpose == WalkPurpose::verify) {
            out.exit_code = kExitInvalid;
            out.top_code = "invalid_input";
            out.top_message = "严格核对要求目录根：" + std::string(root_utf8);
        }
        return out;
    }

    DiskRows<PendingDir> dirs;
    PendingDir root_job;
    root_job.path = std::string(root_utf8);
    if (follow) {
        if (const auto id = directory_id(root_path)) {
            root_job.ancestors.insert(*id);
        }
    }
    dirs.push_back(std::move(root_job));

    // 不用 skip_permission_denied。libstdc++ 在 opendir 得到 EACCES 且带上该选项时会清掉
    // error_code，根目录和深层目录都会变成空迭代并成功返回。顶层必须是
    // permission_denied/5；深层记入 errors，退出码 1。
    const auto enqueue_dir = [&](const std::filesystem::path& child, const std::unordered_set<std::string>& ancestors,
                                 const std::string& rel) {
        auto next_anc = ancestors;
        if (follow) {
            if (const auto id = directory_id(child)) {
                if (ancestors.contains(*id)) {
                    out.errors.push_back(
                        ManifestSkip{rel, "symlink_loop", "跟随目录链接时检测到环（目标为当前路径祖先）：" + rel});
                    out.exit_code = std::max(out.exit_code, kExitNo);
                    return;
                }
                next_anc.insert(*id);
            }
        }
        if (directories) directories->push_back(rel);
        const auto text = child.u8string();
        dirs.push_back(PendingDir{std::string(reinterpret_cast<const char*>(text.data()), text.size()), std::move(next_anc)});
    };

    std::size_t next_directory = 0;
    while (next_directory < dirs.size()) {
        auto job = dirs[next_directory++];
        const auto dir = utf8_to_path(job.path);
        std::error_code it_ec;
        auto it = std::filesystem::directory_iterator(dir, it_ec);
        if (it_ec) {
            const auto rel = dir == root_path ? std::string{} : generic_relative_utf8(dir, root_path);
            const bool perm =
                it_ec == std::errc::permission_denied || it_ec == std::errc::operation_not_permitted;
            if (dir == root_path) {
                const bool missing = it_ec == std::errc::no_such_file_or_directory;
                out.exit_code = perm ? kExitPermission : missing ? kExitNotFound : kExitNo;
                out.top_code = perm ? "permission_denied" : missing ? "not_found" : "partial_failure";
                out.top_message = perm ? ("无法遍历：" + std::string(root_utf8)) : ("遍历失败：" + std::string(root_utf8));
                return out;
            }
            out.errors.push_back(ManifestSkip{rel, perm ? "permission_denied" : "partial_failure",
                                              (perm ? "权限不足：" : "无法遍历：") + rel});
            out.exit_code = std::max(out.exit_code, kExitNo);
            continue;
        }
        const auto end = std::filesystem::directory_iterator();
        for (; it != end && !it_ec; it.increment(it_ec)) {
            const auto& p = it->path();
            if (is_private_workspace(p)) continue;
            const auto rel = generic_relative_utf8(p, root_path);
            // 命中在分类之前：目录整棵剪枝，文件不收录，目录链接也不记部分失败。
            if (path_excluded(rel, exclude)) {
                continue;
            }
            if (is_directory_link(p)) {
                if (!follow) {
                    if (purpose == WalkPurpose::verify && !directories) continue;
                    out.errors.push_back(ManifestSkip{rel, "partial_failure", "跳过目录链接（不跟随）：" + rel});
                    out.exit_code = std::max(out.exit_code, kExitNo);
                    continue;
                }
                enqueue_dir(p, job.ancestors, rel);
                continue;
            }
            std::error_code st_ec;
            const auto entry_st = it->symlink_status(st_ec);
            if (st_ec == std::errc::permission_denied || st_ec == std::errc::operation_not_permitted) {
                out.errors.push_back(ManifestSkip{rel, "permission_denied", "权限不足：" + rel});
                out.exit_code = std::max(out.exit_code, kExitNo);
                continue;
            }
            if (st_ec) {
                out.errors.push_back(ManifestSkip{rel, "io_error", "无法读取目录项：" + rel});
                out.exit_code = kExitNo;
                continue;
            }
            if (std::filesystem::is_directory(entry_st)) {
                enqueue_dir(p, job.ancestors, rel);
                continue;
            }
            if (!(std::filesystem::is_regular_file(entry_st) || std::filesystem::is_symlink(entry_st))) {
                continue;
            }
            out.paths.push_back(rel);
        }
        if (it_ec) {
            const auto rel = dir == root_path ? "." : generic_relative_utf8(dir, root_path);
            out.errors.push_back(ManifestSkip{rel, "io_error", "目录枚举中断：" + rel});
            out.exit_code = kExitNo;
        }
    }

    sort_rel_paths(out.paths);
    if (directories) sort_rel_paths(*directories);
    if (!out.errors.empty() && out.exit_code == kExitOk) {
        out.exit_code = kExitNo;
    }
    return out;
}

ManifestPlan prepare_manifest(std::string_view root_utf8, bool follow,
                              std::span<const std::string> exclude, bool measure, DiskRows<std::string>* directories) {
    ManifestPlan plan;
    auto& out = plan.report;
    out.root = std::string(root_utf8);
    if (root_utf8.empty()) {
        out.exit_code = kExitInvalid;
        out.top_code = "invalid_input";
        out.top_message = "路径为空";
        return plan;
    }

    const auto root_path = utf8_to_path(root_utf8);
    std::error_code ec;
    const auto lst = std::filesystem::symlink_status(root_path, ec);
    if (ec || !std::filesystem::exists(lst)) {
        const bool perm = ec == std::errc::permission_denied || ec == std::errc::operation_not_permitted;
        out.exit_code = perm ? kExitPermission : kExitNotFound;
        out.top_code = perm ? "permission_denied" : "not_found";
        out.top_message = perm ? ("权限不足：" + out.root) : ("路径不存在：" + out.root);
        return plan;
    }

    if (!std::filesystem::is_directory(lst) && !is_directory_link(root_path)) {
        const auto probed = inspect_path(root_utf8);
        if (probed.kind == PathKind::NotRegular) {
            out.exit_code = kExitInvalid;
            out.top_code = "invalid_input";
            out.top_message = probed.message;
            return plan;
        }
        if (directories) {
            out.exit_code = kExitInvalid;
            out.top_code = "invalid_input";
            out.top_message = "--directories 要求目录根";
            return plan;
        }
        auto parent = root_path.parent_path();
        if (parent.empty()) {
            out.root = ".";
        } else {
            auto u8 = parent.u8string();
            out.root = std::string(reinterpret_cast<const char*>(u8.data()), u8.size());
        }
        auto name = root_path.filename().generic_u8string();
        plan.inputs.push_back({std::string(reinterpret_cast<const char*>(name.data()), name.size()),
                               std::string(root_utf8)});
    } else {
        const auto listed = list_regular_relpaths(root_utf8, follow, exclude, directories);
        out.exit_code = listed.exit_code;
        out.top_code = listed.top_code;
        out.top_message = listed.top_message;
        out.errors = listed.errors;
        for (const auto& rel : listed.paths) {
            auto u8 = (root_path / utf8_to_path(rel)).u8string();
            plan.inputs.push_back({rel, std::string(reinterpret_cast<const char*>(u8.data()), u8.size())});
        }
    }
    if (measure) {
        plan.total_bytes = 0;
        for (const auto& input : plan.inputs) {
            add_total(plan.total_bytes, regular_file_size(utf8_to_path(input.open_path)));
        }
    }
    return plan;
}

ManifestWalk hash_manifest(ManifestPlan plan, Algorithm algorithm, ProgressTracker& progress) {
    auto& out = plan.report;
    for (const auto& input : plan.inputs) {
        add_file(out, input.path, input.open_path, algorithm, progress);
    }
    sort_manifest_files(out.files);
    if (!out.errors.empty() && out.exit_code == kExitOk) {
        out.exit_code = kExitNo;
    }
    return std::move(out);
}

ManifestWalk walk_manifest(std::string_view root_utf8, Algorithm algorithm, bool follow,
                           std::span<const std::string> exclude, const ProgressCallback& callback,
                           DiskRows<std::string>* directories) {
    auto plan = prepare_manifest(root_utf8, follow, exclude, static_cast<bool>(callback), directories);
    ProgressTracker progress(callback, plan.inputs.size(), plan.total_bytes);
    return hash_manifest(std::move(plan), algorithm, progress);
}

}  // namespace hashx::core
