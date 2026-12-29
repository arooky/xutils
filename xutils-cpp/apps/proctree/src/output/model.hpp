#pragma once

#include "core/dot.hpp"
#include "core/show.hpp"
#include "core/snapshot.hpp"

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace proctree::output {

struct ErrorInfo {
    std::string code;
    std::string message;
};

struct QuerySpec {
    std::string kind = "all";
    std::optional<std::uint32_t> pid;
    std::optional<std::string> name;
    bool ancestors = false;
    std::vector<std::string> show;
    std::string format = "tree";
    bool watch = false;
    bool once = false;
    std::optional<std::string> interval;
};

struct QueryResult {
    std::string platform;
    QuerySpec query;
    core::SnapshotFields fields;
    bool minimal = false;
    bool diagnostics = false;
    int process_count = 0;
    bool truncated = false;
    bool target_truncated = false;
    std::string dot;
    std::vector<core::TreeNode> roots;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
    std::vector<std::string> warnings;
};

struct RenderOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
    std::vector<core::ShowColumn> show;
    core::OutputFormat format = core::OutputFormat::Tree;
    bool jsonl = false;
};

}  // namespace proctree::output
