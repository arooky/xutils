#pragma once
#include "core/disk_rows.hpp"
#include "core/disk_groups.hpp"

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace hashx::output {

struct ErrorInfo {
    std::string code;
    std::string message;
};
inline auto row_fields(ErrorInfo& row) { return std::tie(row.code, row.message); }

struct FileEntry {
    std::string path;
    std::optional<std::uint64_t> size;
    std::optional<std::string> hash;
    bool ok = true;
    std::optional<ErrorInfo> error;
};
inline auto row_fields(FileEntry& row) { return std::tie(row.path, row.size, row.hash, row.ok, row.error); }

struct HashReport {
    std::string algorithm;
    core::DiskRows<FileEntry> files;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
    // 路径清单整体失败：JSON result 为 null，人类轨只写 stderr。
    bool suppress_result = false;
};

struct CompareSide {
    std::string path;
    std::uint64_t size = 0;
    std::optional<std::string> hash;  // --fast 因 size 不同跳过哈希时为 null
};

struct CompareReport {
    std::string algorithm;
    std::optional<CompareSide> left;
    std::optional<CompareSide> right;
    std::optional<bool> equal;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
};

struct ManifestFileJson {
    std::string path;
    std::uint64_t size = 0;
    std::string hash;
    // GNU 及部分旧 v1 清单不含大小。显式的零字节也必须核对。
    bool has_size = true;
};
inline auto row_fields(ManifestFileJson& row) { return std::tie(row.path, row.size, row.hash, row.has_size); }

struct ManifestSkipJson {
    std::string path;
    std::string code;
    std::string message;
};
inline auto row_fields(ManifestSkipJson& row) { return std::tie(row.path, row.code, row.message); }

inline constexpr std::string_view structure_schema = "hashx/manifest/v2";

struct ManifestReport {
    std::string schema = "hashx/manifest/v1";
    std::string algorithm;
    std::string root;
    core::DiskRows<ManifestFileJson> files;
    core::DiskRows<std::string> directories;
    core::DiskRows<ManifestSkipJson> errors;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
};

struct VerifyFileJson {
    std::string path;
    std::string status;
    std::optional<std::string> expected;
    std::optional<std::string> actual;
    std::optional<ErrorInfo> error;
};
inline auto row_fields(VerifyFileJson& row) { return std::tie(row.path, row.status, row.expected, row.actual, row.error); }

struct VerifyReport {
    std::string algorithm;
    std::string manifest;
    std::string root;
    std::uint64_t checked = 0;
    std::uint64_t matched = 0;
    std::uint64_t mismatched = 0;
    std::uint64_t missing = 0;
    std::uint64_t errored = 0;
    std::uint64_t extra = 0;
    core::DiskRows<VerifyFileJson> files;
    bool structure = false;
    core::DiskRows<VerifyFileJson> directories;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
    // 清单读取失败时退出码仍是 1，但 JSON result 必须为 null。
    bool suppress_result = false;
};

using DuplicateGroupJson = core::PathGroupView;

struct DuplicatesReport {
    std::string algorithm;
    std::string root;
    bool quick = false;
    core::GroupedPaths groups;
    core::DiskRows<ManifestSkipJson> errors;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
};

struct ChangedFileJson {
    std::string path;
    std::string left_hash;
    std::string right_hash;
};
inline auto row_fields(ChangedFileJson& row) { return std::tie(row.path, row.left_hash, row.right_hash); }

struct OfflineDiff {
    std::string schema;
    std::uint64_t unchanged = 0;
    std::uint64_t unchanged_directories = 0;
    core::DiskRows<std::string> added_directories;
    core::DiskRows<std::string> removed_directories;
    bool renames = false;
    core::GroupedPaths old_paths{1};
    core::GroupedPaths new_paths{1};
};

struct DiffReport {
    std::optional<OfflineDiff> offline;
    bool suppress_result = false;
    std::string algorithm;
    std::string left;
    std::string right;
    core::DiskRows<std::string> added;
    core::DiskRows<std::string> removed;
    core::DiskRows<ChangedFileJson> changed;
    core::DiskRows<ManifestSkipJson> errors;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
};

struct RenderOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
};

}  // namespace hashx::output
