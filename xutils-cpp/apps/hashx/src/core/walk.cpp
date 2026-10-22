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

void add_file(ManifestWalk& out, std::string_view display_rel, std::string_view open_path, Algorithm algorithm) {
    auto hashed = hash_file_path(open_path, algorithm);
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

ListedFiles list_regular_relpaths(std::string_view root_utf8, bool follow, std::span<const std::string> exclude) {
    ListedFiles out;
    if (root_utf8.empty()) {
        out.exit_code = kExitInvalid;
        out.top_code = "invalid_input";
        out.top_message = "路径为空";
        return out;
    }

    const auto root_path = utf8_to_path(root_utf8);
    std::error_code ec;
    const auto lst = std::filesystem::symlink_status(root_path, ec);
    if (ec || !std::filesystem::exists(lst)) {
        const bool perm = ec == std::errc::permission_denied || ec == std::errc::operation_not_permitted;
        out.exit_code = perm ? kExitPermission : kExitNotFound;
        out.top_code = perm ? "permission_denied" : "not_found";
        out.top_message = perm ? ("权限不足：" + std::string(root_utf8)) : ("路径不存在：" + std::string(root_utf8));
        return out;
    }

    // 非目录：--strict 无「根下」可扫的普通文件树。
    if (!std::filesystem::is_directory(lst) && !is_directory_link(root_path)) {
        return out;
    }

    struct PendingDir {
        std::filesystem::path dir;
        std::unordered_set<std::string> ancestors;
    };

    std::vector<PendingDir> dirs;
    PendingDir root_job;
    root_job.dir = root_path;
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
        dirs.push_back(PendingDir{child, std::move(next_anc)});
    };

    while (!dirs.empty()) {
        auto job = std::move(dirs.back());
        dirs.pop_back();
        const auto& dir = job.dir;
        std::error_code it_ec;
        auto it = std::filesystem::directory_iterator(dir, it_ec);
        if (it_ec) {
            const auto rel = dir == root_path ? std::string{} : generic_relative_utf8(dir, root_path);
            const bool perm =
                it_ec == std::errc::permission_denied || it_ec == std::errc::operation_not_permitted;
            if (dir == root_path) {
                out.exit_code = perm ? kExitPermission : kExitNo;
                out.top_code = perm ? "permission_denied" : "partial_failure";
                out.top_message = perm ? ("无法遍历：" + std::string(root_utf8)) : ("遍历失败：" + std::string(root_utf8));
                return out;
            }
            out.errors.push_back(ManifestSkip{rel, perm ? "permission_denied" : "partial_failure",
                                              (perm ? "权限不足：" : "无法遍历：") + rel});
            out.exit_code = std::max(out.exit_code, kExitNo);
            continue;
        }
        const auto end = std::filesystem::directory_iterator();
        for (; it != end; it.increment(it_ec)) {
            if (it_ec) {
                it_ec.clear();
                continue;
            }
            const auto& p = it->path();
            const auto rel = generic_relative_utf8(p, root_path);
            // 命中在分类之前：目录整棵剪枝，文件不收录，目录链接也不记部分失败。
            if (path_excluded(rel, exclude)) {
                continue;
            }
            if (is_directory_link(p)) {
                if (!follow) {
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
            if (std::filesystem::is_directory(entry_st)) {
                enqueue_dir(p, job.ancestors, rel);
                continue;
            }
            if (!(std::filesystem::is_regular_file(entry_st) || std::filesystem::is_symlink(entry_st))) {
                continue;
            }
            out.paths.push_back(rel);
        }
    }

    sort_rel_paths(out.paths);
    if (!out.errors.empty() && out.exit_code == kExitOk) {
        out.exit_code = kExitNo;
    }
    return out;
}

ManifestWalk walk_manifest(std::string_view root_utf8, Algorithm algorithm, bool follow,
                           std::span<const std::string> exclude) {
    ManifestWalk out;
    out.root = std::string(root_utf8);
    if (root_utf8.empty()) {
        out.exit_code = kExitInvalid;
        out.top_code = "invalid_input";
        out.top_message = "路径为空";
        return out;
    }

    const auto root_path = utf8_to_path(root_utf8);
    std::error_code ec;
    const auto lst = std::filesystem::symlink_status(root_path, ec);
    if (ec || !std::filesystem::exists(lst)) {
        const bool perm = ec == std::errc::permission_denied || ec == std::errc::operation_not_permitted;
        out.exit_code = perm ? kExitPermission : kExitNotFound;
        out.top_code = perm ? "permission_denied" : "not_found";
        out.top_message = perm ? ("权限不足：" + out.root) : ("路径不存在：" + out.root);
        return out;
    }

    if (!std::filesystem::is_directory(lst) && !is_directory_link(root_path)) {
        const auto probed = inspect_path(root_utf8);
        if (probed.kind == PathKind::NotRegular) {
            out.exit_code = kExitInvalid;
            out.top_code = "invalid_input";
            out.top_message = probed.message;
            return out;
        }
        // 单文件：root 设为父目录，verify 拼接 root/filename 才正确
        auto parent = root_path.parent_path();
        if (parent.empty()) {
            out.root = ".";
        } else {
#ifdef _WIN32
            auto u8 = parent.u8string();
            out.root = std::string(reinterpret_cast<const char*>(u8.data()), u8.size());
#else
            out.root = parent.string();
#endif
        }
        const auto name = [&] {
            auto u8 = root_path.filename().generic_u8string();
            return std::string(reinterpret_cast<const char*>(u8.data()), u8.size());
        }();
        // 单文件是扫描根，不因 --exclude 丢掉用户明确给出的路径。
        add_file(out, name, root_utf8, algorithm);
        sort_manifest_files(out.files);
        return out;
    }

    const auto listed = list_regular_relpaths(root_utf8, follow, exclude);
    out.exit_code = listed.exit_code;
    out.top_code = listed.top_code;
    out.top_message = listed.top_message;
    out.errors = listed.errors;
    for (const auto& rel : listed.paths) {
        const auto native = root_path / utf8_to_path(rel);
#ifdef _WIN32
        auto u8 = native.u8string();
        const std::string open_utf8(reinterpret_cast<const char*>(u8.data()), u8.size());
#else
        const std::string open_utf8 = native.string();
#endif
        add_file(out, rel, open_utf8, algorithm);
    }
    sort_manifest_files(out.files);
    if (!out.errors.empty() && out.exit_code == kExitOk) {
        out.exit_code = kExitNo;
    }
    return out;
}

}  // namespace hashx::core
