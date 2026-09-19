#pragma once

#include "core/dot.hpp"
#include "core/show.hpp"

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace proctree::cli {

struct GlobalOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
    std::optional<std::uint32_t> pid;
    std::optional<std::string> name;
    std::optional<int> depth;
    bool ancestors = false;
    std::vector<core::ShowColumn> show;
    core::OutputFormat format = core::OutputFormat::Tree;
};

#ifdef _WIN32
std::vector<std::string> utf8_command_line();
#endif

}  // namespace proctree::cli
