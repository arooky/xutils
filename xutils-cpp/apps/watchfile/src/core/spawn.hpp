#pragma once

#include <string>
#include <vector>

namespace watchfile::core {

struct SpawnResult {
    bool started = false;
    bool not_found = false;
    int exit_code = 0;
    std::string error;
};

SpawnResult run_command(const std::vector<std::string>& argv);
std::string format_command(const std::vector<std::string>& argv);

}  // namespace watchfile::core
