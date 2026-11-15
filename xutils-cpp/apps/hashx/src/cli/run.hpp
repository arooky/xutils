#pragma once

#include "output/progress.hpp"

#include <functional>
#include <ostream>
#include <string>
#include <vector>

namespace CLI { class App; }

namespace hashx::cli {
int run(int argc, char** argv);
int run_arguments(std::vector<std::string> argv, std::ostream& out, std::ostream& err,
                  bool tty, std::size_t columns = 80, output::ProgressDisplay::Now now =
                      [] { return output::ProgressDisplay::Clock::now(); },
                  const std::function<void(const CLI::App&)>& inspect = {});
}  // namespace hashx::cli
