#pragma once

#include "options.hpp"

#include "output/model.hpp"

namespace pidofx::cli {

output::QueryResult exec_query(const GlobalOptions& opts);

}  // namespace pidofx::cli
