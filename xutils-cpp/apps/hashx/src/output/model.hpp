#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace hashx::output {

struct ErrorInfo {
    std::string code;
    std::string message;
};

struct FileEntry {
    std::string path;
    std::optional<std::uint64_t> size;
    std::optional<std::string> hash;
    bool ok = true;
    std::optional<ErrorInfo> error;
};

struct HashReport {
    std::string algorithm;
    std::vector<FileEntry> files;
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
};

struct ManifestSkipJson {
    std::string path;
    std::string code;
    std::string message;
};

struct ManifestReport {
    std::string schema = "hashx/manifest/v1";
    std::string algorithm;
    std::string root;
    std::vector<ManifestFileJson> files;
    std::vector<ManifestSkipJson> errors;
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

struct VerifyReport {
    std::string algorithm;
    std::string manifest;
    std::string root;
    int checked = 0;
    int matched = 0;
    int mismatched = 0;
    int missing = 0;
    int errored = 0;
    int extra = 0;
    std::vector<VerifyFileJson> files;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
    // 清单读取失败时退出码仍是 1，但 JSON result 必须为 null。
    bool suppress_result = false;
};

struct DuplicateGroupJson {
    std::string hash;
    std::vector<std::string> paths;
};

struct DuplicatesReport {
    std::string algorithm;
    std::string root;
    bool quick = false;
    std::vector<DuplicateGroupJson> groups;
    std::vector<ManifestSkipJson> errors;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
};

struct ChangedFileJson {
    std::string path;
    std::string left_hash;
    std::string right_hash;
};

struct DiffReport {
    std::string algorithm;
    std::string left;
    std::string right;
    std::vector<std::string> added;
    std::vector<std::string> removed;
    std::vector<ChangedFileJson> changed;
    std::vector<ManifestSkipJson> errors;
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
