#pragma once

#include <string>
#include <string_view>
#include <vector>

namespace proctree::core {

enum class ShowColumn { Path, Memory, User };

struct ParseShowResult {
    bool ok = false;
    std::vector<ShowColumn> columns;
    std::string error;
};

ParseShowResult parse_show(std::string_view spec);

inline constexpr std::string_view show_column_name(ShowColumn c) {
    switch (c) {
        case ShowColumn::Path:
            return "path";
        case ShowColumn::Memory:
            return "memory";
        case ShowColumn::User:
            return "user";
    }
    return "";
}

}  // namespace proctree::core
