#pragma once

#include <chrono>
#include <optional>
#include <string>
#include <vector>

namespace watchfile::cli {

struct GlobalOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
    bool dry_run = false;
    bool once = false;
    bool recursive = false;
    bool then_flag = false;
    bool initial = false;
    bool hash = false;
    bool diff = false;
    std::string path;
    std::chrono::milliseconds debounce{300};
    std::optional<std::chrono::milliseconds> timeout;
    std::optional<std::chrono::milliseconds> poll;
    std::vector<std::string> exclude;
    std::vector<std::string> ext;
    std::vector<std::string> then_cmd;
};

#ifdef _WIN32
std::vector<std::string> utf8_command_line();
#endif

}  // namespace watchfile::cli
