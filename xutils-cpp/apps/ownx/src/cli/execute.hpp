#pragma once

#include "options.hpp"

#include "output/model.hpp"

namespace ownx::cli {

output::QueryResult exec_query(const GlobalOptions& opts);

}  // namespace ownx::cli
