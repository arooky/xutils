#pragma once

#include "core/match.hpp"

#include <optional>
#include <string>
#include <vector>

namespace pidofx::output {

struct ErrorInfo {
    std::string code;
    std::string message;
};

struct QueryResult {
    std::string platform;
    std::vector<std::string> queries;
    int match_count = 0;
    std::vector<core::ProcessRecord> processes;
    bool include_command_line = false;
    bool hide_queries = false;
    std::optional<std::size_t> command_line_unavailable;
    bool include_parent = false;
    bool include_diagnostics = false;
    bool include_paths = false;
    bool include_started = false;
    bool include_memory = false;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
};

struct RenderOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
};

}  // namespace pidofx::output
