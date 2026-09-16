#pragma once

#include "tree.hpp"

#include <string>
#include <vector>

namespace proctree::core {

struct Snapshot {
    bool ok = false;
    std::string platform;
    std::vector<ProcessRecord> processes;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
};

Snapshot take_snapshot();

}  // namespace proctree::core
