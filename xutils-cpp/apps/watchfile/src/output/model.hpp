#pragma once

#include "core/event.hpp"

#include <optional>
#include <string>

namespace watchfile::output {

struct ErrorInfo {
    std::string code;
    std::string message;
};

struct EventResult {
    std::string time;
    core::EventKind kind = core::EventKind::Modified;
    std::string path;
    std::optional<std::string> old_path;
    std::uint64_t count = 1;
    bool overflowed = false;
    std::string backend;
    bool include_hash = false;
    std::optional<std::string> hash;
    bool include_diff = false;
    bool has_diff = false;
    std::string diff;
    bool diff_truncated = false;
    bool diff_cache_limited = false;
    std::optional<int> then_exit_code;
};

struct RenderOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
};

}  // namespace watchfile::output
