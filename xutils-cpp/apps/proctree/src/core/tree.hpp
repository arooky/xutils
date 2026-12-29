#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace proctree::core {

struct ProcessRecord {
    std::uint32_t pid = 0;
    std::uint32_t ppid = 0;
    std::string name;
    std::optional<std::string> exe_path;
    std::optional<int> session_id;
    std::optional<int> thread_count;
    std::optional<bool> wow64;
    std::optional<std::string> state;
    std::optional<int> uid;
    std::optional<std::string> cmdline;
    std::optional<std::string> exe;
    std::optional<std::uint64_t> memory;
    std::optional<std::string> user;
};

struct TreeNode {
    ProcessRecord proc;
    std::vector<TreeNode> children;

    TreeNode() = default;
    TreeNode(const TreeNode& other);
    TreeNode& operator=(const TreeNode& other);
    TreeNode(TreeNode&&) noexcept = default;
    TreeNode& operator=(TreeNode&&) noexcept = default;
    ~TreeNode();

private:
    // 仅在销毁过程中串起当前下降路径，不参与查询或复制。
    TreeNode* destruction_parent_ = nullptr;
};

enum class QueryKind { All, Pid, Name };

struct Query {
    QueryKind kind = QueryKind::All;
    std::optional<std::uint32_t> pid;
    std::optional<std::string> name;
    std::optional<int> depth;
    bool ancestors = false;
};

struct ForestResult {
    std::vector<TreeNode> roots;
    int process_count = 0;
    bool truncated = false;
    bool target_truncated = false;
    std::vector<std::string> warnings;
    bool found = true;
    int match_count = 0;
};

bool name_matches(std::string_view process_name, std::string_view query, bool windows_names);

ForestResult build_forest(const std::vector<ProcessRecord>& records, const Query& query, bool windows_names);

}  // namespace proctree::core
