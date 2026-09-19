#pragma once

#include "show.hpp"
#include "tree.hpp"

#include <string>
#include <string_view>
#include <vector>

namespace proctree::core {

enum class OutputFormat { Tree, Dot };

struct ParseFormatResult {
    bool ok = false;
    OutputFormat format = OutputFormat::Tree;
    std::string error;
};

ParseFormatResult parse_format(std::string_view spec);

inline constexpr std::string_view format_name(OutputFormat f) {
    switch (f) {
        case OutputFormat::Dot:
            return "dot";
        case OutputFormat::Tree:
            return "tree";
    }
    return "tree";
}

/// 从同一棵展示树生成 Graphviz；不重新组树。
std::string format_dot(const std::vector<TreeNode>& roots, const std::vector<ShowColumn>& show, bool windows,
                       bool verbose);

}  // namespace proctree::core
