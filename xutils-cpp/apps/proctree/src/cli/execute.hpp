#pragma once

#include "options.hpp"
#include "core/snapshot.hpp"

#include "output/model.hpp"

namespace proctree::cli {

output::QueryResult exec_query(const GlobalOptions& opts, core::SnapshotProbe* probe = nullptr);

}  // namespace proctree::cli
