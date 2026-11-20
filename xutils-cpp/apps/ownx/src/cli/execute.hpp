#pragma once

#include "options.hpp"
#include "core/snapshot.hpp"

#include "output/model.hpp"

namespace ownx::cli {

// 窄查询缝用于验证空结果和错误，不绕过 PID 解析。
output::QueryResult exec_maps(const GlobalOptions& opts,
    core::MapsSnapshot (*query)(std::uint32_t) = core::take_maps_snapshot);
output::QueryResult exec_query(const GlobalOptions& opts);

}  // namespace ownx::cli
