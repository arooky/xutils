#pragma once

#include "model.hpp"

#include <ostream>
#include <string_view>

namespace proctree::output {

void write_error_envelope(std::ostream& out, std::string_view code, std::string_view message,
                         bool compact = false);
void write_query(std::ostream& out, std::ostream& err, const QueryResult& report, const RenderOptions& opts);

}  // namespace proctree::output
