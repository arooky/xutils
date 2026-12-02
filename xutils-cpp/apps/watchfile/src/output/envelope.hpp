#pragma once

#include "model.hpp"

#include <ostream>
#include <string_view>

namespace watchfile::output {

void write_error_envelope(std::ostream& out, std::string_view code, std::string_view message);
void write_human_error(std::ostream& err, std::string_view message);
bool write_event(std::ostream& out, std::ostream& err, const EventResult& ev, const RenderOptions& opts);
bool flush_standard_streams();
std::string format_rfc3339();
std::string format_human_time();

}  // namespace watchfile::output
