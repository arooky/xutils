#pragma once

#include "options.hpp"

#include "output/model.hpp"

namespace watchfile::cli {

int exec_watch(const GlobalOptions& opts, const output::RenderOptions& render);

}  // namespace watchfile::cli
