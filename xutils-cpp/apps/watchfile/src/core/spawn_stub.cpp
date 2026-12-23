#include "spawn.hpp"

namespace watchfile::core {

std::string format_command(const std::vector<std::string>& argv) {
    std::string s;
    for (std::size_t i = 0; i < argv.size(); ++i) {
        if (i > 0) {
            s.push_back(' ');
        }
        s += argv[i];
    }
    return s;
}

SpawnResult run_command(const std::vector<std::string>&, SpawnOptions) {
    SpawnResult r;
    r.error = "当前平台不受支持";
    return r;
}

}  // namespace watchfile::core
