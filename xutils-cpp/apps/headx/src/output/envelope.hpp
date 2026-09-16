#pragma once

#include "model.hpp"

#include <ostream>
#include <string_view>

namespace headx::output {

void write_error_envelope(std::ostream& out, std::string_view code, std::string_view message);
void write_inspect(std::ostream& out, std::ostream& err, const InspectReport& report, const RenderOptions& opts);

}  // namespace headx::output
