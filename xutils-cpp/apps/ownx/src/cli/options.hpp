#pragma once

#include <string>
#include <vector>

namespace ownx::cli {

enum class QueryMode { Port, File, Dll, Pid, Service, Udp, Socket, Files, Maps };

struct GlobalOptions {
    bool json = false;
    bool diagnostics = false;
    bool explain = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
    QueryMode mode = QueryMode::Port;
    std::string command = "ownx";
    std::string port_text;
    std::string path_text;
    std::string module_text;
    std::string pid_text;
    std::string service_text;
};

#ifdef _WIN32
std::vector<std::string> utf8_command_line();
#endif

}  // namespace ownx::cli
