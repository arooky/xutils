#pragma once

#include "options.hpp"

#include "output/model.hpp"

#include <span>
#include <string>
#include <vector>

namespace hashx::cli {

output::HashReport exec_hash(const GlobalOptions& opts, const std::vector<std::string>& paths);
// 先完整读取并校验清单，再复用 exec_hash；清单级失败不产生任何逐项结果。
output::HashReport exec_hash_files_from(const GlobalOptions& opts, const std::string& source);
output::HashReport exec_hash_files0_from(const GlobalOptions& opts, const std::string& source);
output::CompareReport exec_compare(const GlobalOptions& opts, const std::string& left, const std::string& right,
                                   bool fast);
output::ManifestReport exec_manifest(const GlobalOptions& opts, const std::string& root, bool follow,
                                     std::span<const std::string> exclude, bool directories = false);
output::VerifyReport exec_verify(const GlobalOptions& opts, const std::string& manifest_file,
                                 const std::string& root_override, bool has_root_override, bool strict,
                                 std::span<const std::string> exclude);
output::DuplicatesReport exec_duplicates(const GlobalOptions& opts, const std::string& root, bool quick,
                                         std::span<const std::string> exclude);
output::DiffReport exec_manifest_diff(const GlobalOptions& opts, const std::string& left, const std::string& right,
                                      bool renames);
output::DiffReport exec_diff(const GlobalOptions& opts, const std::string& left, const std::string& right,
                             std::span<const std::string> exclude);

}  // namespace hashx::cli
