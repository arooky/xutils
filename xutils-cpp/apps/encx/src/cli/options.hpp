#pragma once

#include <string>
#include <vector>

namespace encx::cli {

struct GlobalOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
};

#ifdef _WIN32
std::vector<std::string> utf8_command_line();
#endif

}  // namespace encx::cli
