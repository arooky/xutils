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

// Windows 的父进程号随枚举项一起取得。Linux 在命中后才打开 stat。
Snapshot take_snapshot(bool with_parent, const SnapshotReader* reader = nullptr);

struct CommandLineCoverage {
    std::size_t available = 0;
    std::size_t unavailable = 0;
    int exit_code = kExitOk;
};

// 按命令行匹配时覆盖整份快照。仅显示时传入已按名称筛出的进程。
CommandLineCoverage read_command_lines(std::vector<ProcessRecord>& rows, bool include_self,
                                       const SnapshotReader* reader = nullptr);

struct DetailFields {
    bool parent;
    bool paths;
    bool started;
    bool memory;
};

// 仅处理已匹配、去重的行。可选信息不可读时保留原有空值，并保留命中行。
void read_details(std::vector<ProcessRecord>& matches, DetailFields fields);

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
