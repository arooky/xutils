#include "fsx.hpp"

#include <map>
#include <utility>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#else
#include <sys/stat.h>
#endif

namespace encx::core {
namespace {
namespace fs = std::filesystem;

struct PathLess {
    bool operator()(const fs::path& a, const fs::path& b) const {
#ifdef _WIN32
        return CompareStringOrdinal(a.c_str(), -1, b.c_str(), -1, TRUE) == CSTR_LESS_THAN;
#else
        return a < b;
#endif
    }
};

// 目录项名覆盖尚不存在的 .bak。已存在的普通文件另按物理身份检查硬链接和符号链接别名。
using FileId = std::pair<std::uint64_t, std::uint64_t>;

std::optional<FileId> file_id(const fs::path& path) {
#ifdef _WIN32
    const auto file = CreateFileW(path.c_str(), 0, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                  nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return std::nullopt;
    BY_HANDLE_FILE_INFORMATION info{};
    const bool ok = GetFileType(file) == FILE_TYPE_DISK && GetFileInformationByHandle(file, &info);
    CloseHandle(file);
    if (!ok || (info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) return std::nullopt;
    return FileId{info.dwVolumeSerialNumber, (std::uint64_t{info.nFileIndexHigh} << 32) | info.nFileIndexLow};
#else
    struct stat st{};
    if (::stat(path.c_str(), &st) != 0 || !S_ISREG(st.st_mode)) return std::nullopt;
    return FileId{st.st_dev, st.st_ino};
#endif
}

class BackupPlan {
    std::map<fs::path, fs::path> parents_;
    std::map<fs::path, std::string_view, PathLess> entries_;
    std::map<FileId, std::string_view> files_;

public:
    std::optional<WriteError> add(std::string_view input, bool will_write) {
        const auto path = utf8_to_path(input);
        auto parent = path.parent_path();
        if (parent.empty()) parent = ".";
        auto [it, inserted] = parents_.try_emplace(parent);
        if (inserted) {
            // 只解析父目录，不在遇到符号链接前消去 ..，也不要求末段已经存在。
            std::error_code ec;
            it->second = fs::canonical(parent, ec);
            if (ec) it->second = parent;
        }
        const auto key = it->second / path.filename();
        if (auto other = reserve(key, path, input)) return message(*other, input);
        if (will_write) {
            auto backup_key = key;
            backup_key += ".bak";
            auto backup_path = path;
            backup_path += ".bak";
            std::error_code ec;
            const auto status = fs::symlink_status(backup_path, ec);
            if (status.type() != fs::file_type::not_found) {
                const auto name = path_to_utf8(backup_path);
                if (ec) return WriteError{"无法检查备份路径：" + name + "。本批未写入。"};
                return WriteError{"备份路径冲突：" + name + " 已存在。请先把旧备份移到输入目录外，本批未写入。",
                                  kExitInvalid};
            }
            // 不存在的备份只需保留名字，不打开可能刚被其它进程创建的对象。
            const auto [entry, unique] = entries_.emplace(backup_key, input);
            if (!unique) return message(entry->second, input);
        }
        return std::nullopt;
    }

private:
    std::optional<std::string_view> reserve(const fs::path& key, const fs::path& path, std::string_view input) {
        const auto [entry, unique] = entries_.emplace(key, input);
        if (!unique) return entry->second;
        if (const auto id = file_id(path)) {
            const auto [file, added] = files_.emplace(*id, input);
            if (!added) return file->second;
        }
        return std::nullopt;
    }

    static WriteError message(std::string_view first, std::string_view second) {
        return {"输入或 .bak 备份路径冲突：" + std::string(first) + " 与 " + std::string(second) +
                "。请检查重复输入和备份名称，本批未写入。", kExitInvalid};
    }
};
}  // namespace

std::optional<WriteError> check_backup_plan(std::span<const std::string> paths, std::span<const ListResult> lists) {
    BackupPlan plan;
    for (std::size_t i = 0; i < lists.size(); ++i) {
        if (lists[i].failed_top) {
            if (auto error = plan.add(paths[i], false)) return error;
        }
        for (const auto& file : lists[i].files) {
            if (auto error = plan.add(file.open_utf8, true)) return error;
        }
    }
    return std::nullopt;
}

}  // namespace encx::core
