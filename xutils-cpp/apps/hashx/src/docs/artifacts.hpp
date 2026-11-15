#pragma once

#include <string>
#include <string_view>

namespace hashx::docs {
std::string completion_script(std::string_view shell);
std::string man_page();
}  // namespace hashx::docs
