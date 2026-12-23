#pragma once

#include <atomic>
#include <string>
#include <vector>

namespace watchfile::core {

struct SpawnResult {
    bool started = false;
    bool not_found = false;
    bool stopped = false;
    int exit_code = 0;
    std::string error;
};

struct SpawnOptions {
    bool stdout_to_stderr = false;
    const std::atomic<bool>* stop = nullptr;

    bool stopping() const { return stop && stop->load(); }
};

SpawnResult run_command(const std::vector<std::string>& argv, SpawnOptions options = {});
std::string format_command(const std::vector<std::string>& argv);

}  // namespace watchfile::core
