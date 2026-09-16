#pragma once

#include "model.hpp"

#include <ostream>
#include <string_view>

namespace encx::output {

void write_error_envelope(std::ostream& out, std::string_view command, std::string_view code,
                          std::string_view message);
void write_report(std::ostream& out, std::ostream& err, const Report& report, const RenderOptions& opts);

}  // namespace encx::output
