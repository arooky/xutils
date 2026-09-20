#pragma once

#include "options.hpp"

#include "output/model.hpp"

#include <chrono>
#include <functional>
#include <ostream>

namespace proctree::cli {

struct WatchDeps {
    std::function<output::QueryResult()> query;
    std::function<std::chrono::steady_clock::time_point()> now;
    std::function<void(std::chrono::milliseconds)> sleep;
    std::function<bool()> stdout_tty;
    std::function<bool()> stopped;
};

int run_watch(const GlobalOptions& opts, const output::RenderOptions& render, std::ostream& out,
              std::ostream& err, WatchDeps deps);

}  // namespace proctree::cli
