#pragma once

#include "exit_codes.hpp"
#include "match.hpp"

#include <string>
#include <utility>
#include <vector>

namespace pidofx::core {

struct SnapshotReader;

struct Snapshot {
    bool ok = false;
    std::string platform;
    std::vector<ProcessRecord> processes;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
};

Snapshot take_snapshot(bool with_command_line = false, bool with_parent = false, bool with_paths = false,
                       bool with_started = false, bool with_memory = false, const SnapshotReader* reader = nullptr);

// 枚举中断不能作为空结果或部分匹配返回。
inline Snapshot interrupted_snapshot(std::string platform, bool denied) {
    Snapshot s;
    s.platform = std::move(platform);
    s.error_code = denied ? "permission_denied" : "io_error";
    s.error_message = denied ? "进程枚举中断，权限不足" : "进程枚举中断，无法取得完整快照";
    s.exit_code = denied ? kExitPermission : kExitNo;
    return s;
}

}  // namespace pidofx::core
