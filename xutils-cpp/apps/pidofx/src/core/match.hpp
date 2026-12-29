#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace pidofx::core {

struct ProcessRecord {
    std::uint32_t pid = 0;
    std::uint32_t ppid = 0;
    bool ppid_available = false;
    bool is_query_process = false;
    std::string name;
    std::optional<std::string> command_line;
    std::string exe_path;
    std::string started_at;
    std::optional<std::uint64_t> rss_bytes;
};

bool name_matches(std::string_view process_name, std::string_view query, bool windows_names);

// cmdline 子串：Windows ASCII 大小写不敏感；Linux 大小写敏感。空 cmdline 永不命中。
bool command_line_matches(std::string_view cmdline, std::string_view query, bool windows_names);

// 并集匹配：任一查询命中即入结果；按 pid 升序、同 pid 去重。纯函数，无 I/O。
// match_command_line 为真时还按 cmdline 子串查其他进程。查询进程自身只参与名字匹配。
std::vector<ProcessRecord> select_matches(const std::vector<ProcessRecord>& records,
                                          const std::vector<std::string>& queries, bool windows_names,
                                          bool match_command_line = false);

}  // namespace pidofx::core
