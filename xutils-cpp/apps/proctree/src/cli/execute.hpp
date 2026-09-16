#pragma once

#include "options.hpp"

#include "output/model.hpp"

namespace proctree::cli {

output::QueryResult exec_query(const GlobalOptions& opts);

}  // namespace proctree::cli
