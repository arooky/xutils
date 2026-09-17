#pragma once

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace pidofx::core {

struct ProcessRecord {
    std::uint32_t pid = 0;
    std::string name;
};

bool name_matches(std::string_view process_name, std::string_view query, bool windows_names);

// 并集匹配：任一查询命中即入结果；按 pid 升序、同 pid 去重。纯函数，无 I/O。
std::vector<ProcessRecord> select_matches(const std::vector<ProcessRecord>& records,
                                          const std::vector<std::string>& queries, bool windows_names);

}  // namespace pidofx::core
