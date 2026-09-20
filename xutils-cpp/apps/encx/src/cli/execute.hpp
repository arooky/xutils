#pragma once

#include "options.hpp"

#include "output/model.hpp"

#include <optional>
#include <string>
#include <vector>

namespace encx::cli {

output::Report exec_inspect(const GlobalOptions& opts, const std::vector<std::string>& paths,
                            const std::optional<std::string>& expect_encoding,
                            const std::optional<std::string>& expect_newline, bool control_characters,
                            const std::vector<std::string>& exclude);

output::Report exec_convert(const GlobalOptions& opts, const std::vector<std::string>& paths, std::string from,
                            std::string to, bool dry_run, bool backup, const std::vector<std::string>& exclude);

output::Report exec_newline(const GlobalOptions& opts, const std::vector<std::string>& paths, std::string from,
                            std::string to, bool dry_run, bool backup, const std::vector<std::string>& exclude);

output::Report exec_find(const GlobalOptions& opts, const std::vector<std::string>& paths, std::string not_encoding,
                         const std::vector<std::string>& exclude);

}  // namespace encx::cli
