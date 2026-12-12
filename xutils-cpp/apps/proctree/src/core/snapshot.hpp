#pragma once

#include "exit_codes.hpp"
#include "tree.hpp"

#include <string>
#include <vector>

namespace proctree::core {

struct Snapshot {
    bool ok = false;
    std::string platform;
    std::vector<ProcessRecord> processes;
    std::string error_code;
    std::string error_message;
    int exit_code = 0;
};

// 枚举整体失败，不能拿已经收集的节点去判定匹配或组树。
inline Snapshot enumeration_error(const std::string& platform, bool denied) {
    Snapshot failed;
    failed.platform = platform;
    failed.error_code = denied ? "permission_denied" : "io_error";
    failed.error_message = denied ? "枚举进程时权限不足，已丢弃不完整快照" : "枚举进程中断，已丢弃不完整快照";
    failed.exit_code = denied ? kExitPermission : kExitIo;
    return failed;
}

struct SnapshotProbe;
struct SnapshotFields {
    bool path = false;
    bool memory = false;
    bool user = false;
    bool machine_details = false;  // Linux 命令行、Windows 会话和 WOW64。
};

Snapshot take_snapshot(SnapshotFields fields, SnapshotProbe* probe = nullptr);

}  // namespace proctree::core
