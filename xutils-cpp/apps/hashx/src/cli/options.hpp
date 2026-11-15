#pragma once

#include "core/progress.hpp"

#include <ostream>
#include <string>
#include <vector>

namespace hashx::cli {

struct GlobalOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
    std::string algorithm = "sha256";
    bool algorithm_explicit = false;
    bool progress = false;
    core::ProgressCallback progress_callback;
    std::function<void()> clear_progress;
    std::ostream* diagnostics = nullptr;
};

#ifdef _WIN32
// 宽命令行 → UTF-8 argv（含 argv[0]）。
std::vector<std::string> utf8_command_line();
#endif

}  // namespace hashx::cli
