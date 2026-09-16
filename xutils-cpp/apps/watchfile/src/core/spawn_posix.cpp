#include "spawn.hpp"

#include <sys/wait.h>
#include <unistd.h>

#include <cerrno>
#include <cstring>
#include <vector>

namespace watchfile::core {

std::string format_command(const std::vector<std::string>& argv) {
    std::string s;
    for (std::size_t i = 0; i < argv.size(); ++i) {
        if (i > 0) {
            s.push_back(' ');
        }
        if (argv[i].find_first_of(" \t\"") != std::string::npos || argv[i].empty()) {
            s.push_back('"');
            s += argv[i];
            s.push_back('"');
        } else {
            s += argv[i];
        }
    }
    return s;
}

SpawnResult run_command(const std::vector<std::string>& argv) {
    SpawnResult r;
    if (argv.empty()) {
        r.not_found = true;
        r.error = "命令为空";
        return r;
    }
    const pid_t pid = fork();
    if (pid < 0) {
        r.error = "fork 失败";
        return r;
    }
    if (pid == 0) {
        std::vector<char*> args;
        std::vector<std::string> copy = argv;
        for (auto& a : copy) {
            args.push_back(a.data());
        }
        args.push_back(nullptr);
        execvp(copy[0].c_str(), args.data());
        _exit(errno == ENOENT ? 127 : 126);
    }
    int status = 0;
    waitpid(pid, &status, 0);
    if (WIFEXITED(status)) {
        const int code = WEXITSTATUS(status);
        if (code == 127) {
            r.not_found = true;
            r.error = "找不到命令：" + argv[0];
            return r;
        }
        r.started = true;
        r.exit_code = code;
        return r;
    }
    r.started = true;
    r.exit_code = 1;
    return r;
}

}  // namespace watchfile::core
