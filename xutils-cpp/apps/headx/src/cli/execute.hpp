#pragma once

#include "options.hpp"

#include "output/model.hpp"

#include <string>
#include <vector>

namespace headx::cli {

output::InspectReport exec_inspect(const GlobalOptions& opts, const std::vector<std::string>& paths);

}  // namespace headx::cli
