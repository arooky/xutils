#pragma once

#include <string>
#include <vector>

namespace pidofx::cli {

struct GlobalOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
    bool command_line = false;
    bool show_command_line = false;
    bool parent = false;
    bool diagnostics = false;
    bool paths = false;
    bool started = false;
    bool memory = false;
    std::vector<std::string> names;
};

#ifdef _WIN32
std::vector<std::string> utf8_command_line();
#endif

}  // namespace pidofx::cli
