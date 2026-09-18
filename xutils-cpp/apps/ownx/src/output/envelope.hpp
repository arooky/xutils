#pragma once

#include "model.hpp"

#include <ostream>
#include <string_view>

namespace ownx::output {

void write_error_envelope(std::ostream& out, std::string_view command, std::string_view code,
                          std::string_view message);
void write_query(std::ostream& out, std::ostream& err, const QueryResult& report, const RenderOptions& opts);

}  // namespace ownx::output
