#pragma once

#include "match.hpp"

#include <string>
#include <vector>

namespace pidofx::core {

struct Snapshot {
    bool ok = false;
    std::string platform;
    std::vector<ProcessRecord> processes;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
};

Snapshot take_snapshot(bool with_command_line = false, bool with_parent = false, bool with_paths = false,
                       bool with_started = false, bool with_memory = false);

}  // namespace pidofx::core
