#pragma once

#include <string>
#include <vector>

namespace headx::cli {

struct GlobalOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    bool entries = false;
    bool chunks = false;
    bool pe = false;
    bool sections = false;
    bool custom_names = false;
    bool load_commands = false;
    int verbose = 0;
};

#ifdef _WIN32
std::vector<std::string> utf8_command_line();
#endif

}  // namespace headx::cli
