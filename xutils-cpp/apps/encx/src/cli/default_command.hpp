#pragma once

#include <string>
#include <string_view>
#include <vector>

namespace encx::cli {

// 只选择默认动作；选项是否合法仍由唯一的 CLI11 命令树校验。
inline bool default_inspect_requested(const std::vector<std::string>& args) {
    bool inspection_option = false;
    for (std::size_t i = 1; i < args.size(); ++i) {
        const std::string_view word = args[i];
        if (word == "--") return true;
        if (word == "--expect-encoding" || word == "--expect-newline" || word == "--exclude" || word == "--files0-from") {
            inspection_option = true;
            if (i + 1 < args.size()) ++i;
            continue;
        }
        if (word.starts_with("--expect-encoding=") || word.starts_with("--expect-newline=") ||
            word.starts_with("--files0-from=") || word.starts_with("--exclude=") || word == "--control-characters") {
            inspection_option = true;
            continue;
        }
        if (!word.empty() && word.front() == '-' && word != "-") continue;
        return word != "inspect" && word != "find" && word != "convert" &&
               word != "newline" && word != "completion" && word != "man";
    }
    return inspection_option;
}

}  // namespace encx::cli
