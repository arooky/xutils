#pragma once

#include "options.hpp"

#include "core/snapshot.hpp"
#include "output/model.hpp"

namespace pidofx::cli {

output::QueryResult exec_query(const GlobalOptions& opts, const core::SnapshotReader* reader = nullptr);

}  // namespace pidofx::cli
