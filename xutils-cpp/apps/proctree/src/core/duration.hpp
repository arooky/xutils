#pragma once

#include <chrono>
#include <optional>
#include <string>
#include <string_view>

namespace proctree::core {

struct ParsedDuration {
    std::optional<std::chrono::milliseconds> value;
    std::string error;
};

ParsedDuration parse_duration(std::string_view input);

}  // namespace proctree::core
