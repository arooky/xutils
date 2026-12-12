#include "execute.hpp"

#include "core/exit_codes.hpp"
#include "core/parse.hpp"
#include "core/snapshot.hpp"

#include <string>

namespace ownx::cli {
namespace {

output::QueryResult exec_port(const GlobalOptions& opts) {
    output::QueryResult report;
    report.kind = output::QueryKind::Port;
    report.command = "ownx";

    if (opts.port_text.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少端口"};
        return report;
    }

    const auto parsed = core::parse_port(opts.port_text);
    if (!parsed.ok) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{parsed.error_code, parsed.error_message};
        return report;
    }
    report.port = parsed.port;

    const auto snap = core::take_snapshot(parsed.port);
    report.platform = snap.platform;
    report.gap = snap.gap;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        return report;
    }

    report.listeners = snap.listeners;
    report.listener_count = static_cast<int>(report.listeners.size());
    if (report.listeners.empty()) {
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"no_listener",
                                         "没有进程监听 TCP 端口 " + std::to_string(parsed.port)};
        return report;
    }

    bool any_pid = false;
    for (const auto& l : report.listeners) {
        if (l.pid != 0) {
            any_pid = true;
        } else {
            report.gap = core::Gap::Owner;
        }
    }
    if (!any_pid) {
        report.exit_code = core::kExitPermission;
        report.error = output::ErrorInfo{"permission_denied", "无法解析监听该端口的进程"};
        report.unattributed_records = report.listeners.size();
        report.listeners.clear();
        report.listener_count = 0;
        return report;
    }

    report.exit_code = core::kExitOk;
    return report;
}

output::QueryResult exec_file(const GlobalOptions& opts) {
    output::QueryResult report;
    report.kind = output::QueryKind::File;
    report.command = "file";
    report.path = opts.path_text;

    if (opts.path_text.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少路径"};
        return report;
    }

    const auto snap = core::take_file_snapshot(opts.path_text);
    report.platform = snap.platform;
    report.gap = snap.gap;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        return report;
    }

    report.visibility_limited = snap.visibility_limited;
    report.holders = snap.holders;
    report.holder_count = static_cast<int>(report.holders.size());
    if (report.holders.empty()) {
        report.exit_code = core::kExitNo;
        std::string message = report.platform == "linux" ? "可见范围内未发现持有者" : "没有进程占用该文件";
        if (report.visibility_limited) message += "，部分进程读取受限，无法排除其他占用";
        report.error = output::ErrorInfo{"no_holder", message};
        return report;
    }

    bool any_pid = false;
    for (const auto& h : report.holders) {
        if (h.pid != 0) {
            any_pid = true;
        } else {
            report.gap = core::Gap::Owner;
        }
    }
    if (!any_pid) {
        report.exit_code = core::kExitPermission;
        report.error = output::ErrorInfo{"permission_denied", "无法解析占用该文件的进程"};
        report.unattributed_records = report.holders.size();
        report.holders.clear();
        report.holder_count = 0;
        return report;
    }

    report.exit_code = core::kExitOk;
    return report;
}

output::QueryResult exec_pid(const GlobalOptions& opts) {
    output::QueryResult report;
    report.kind = output::QueryKind::Pid;
    report.command = "pid";

    if (opts.pid_text.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少 PID"};
        return report;
    }

    const auto parsed = core::parse_pid(opts.pid_text);
    if (!parsed.ok) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{parsed.error_code, parsed.error_message};
        return report;
    }
    report.pid = parsed.pid;

    const auto snap = core::take_pid_snapshot(parsed.pid);
    report.platform = snap.platform;
    report.gap = snap.gap;
    report.process_name = snap.name;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        return report;
    }

    report.pid_listeners = snap.listeners;
    report.listener_count = static_cast<int>(report.pid_listeners.size());
    if (report.pid_listeners.empty()) {
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"no_listener",
                                         "进程 " + std::to_string(parsed.pid) + " 没有监听 TCP 端口"};
        return report;
    }

    report.exit_code = core::kExitOk;
    return report;
}

output::QueryResult exec_service(const GlobalOptions& opts) {
    output::QueryResult report;
    report.kind = output::QueryKind::Service;
    report.command = "service";
    report.service = opts.service_text;

    const auto parsed = core::parse_service_name(opts.service_text);
    if (!parsed.ok) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{parsed.error_code, parsed.error_message};
        return report;
    }

    const auto snap = core::take_service_snapshot(parsed.name);
    report.platform = snap.platform;
    report.gap = snap.gap;
    report.service = snap.service.empty() ? parsed.name : snap.service;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        return report;
    }

    report.pid = snap.pid;
    report.process_name = snap.name;
    report.exit_code = core::kExitOk;
    return report;
}

}  // namespace

output::QueryResult exec_dll(const GlobalOptions& opts) {
    output::QueryResult report;
    report.kind = output::QueryKind::Dll;
    report.command = "dll";
    report.module = opts.module_text;

    const auto parsed = core::parse_module_name(opts.module_text);
    if (!parsed.ok) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{parsed.error_code, parsed.error_message};
        return report;
    }

    const auto snap = core::take_dll_snapshot(parsed.original, parsed.basename);
    report.platform = snap.platform;
    report.gap = snap.gap;
    report.module = snap.module.empty() ? parsed.original : snap.module;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        return report;
    }

    report.holders = snap.holders;
    report.holder_count = static_cast<int>(report.holders.size());
    if (report.holders.empty()) {
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"no_holder", "没有进程加载该模块"};
        return report;
    }

    bool any_pid = false;
    for (const auto& h : report.holders) {
        if (h.pid != 0) {
            any_pid = true;
        } else {
            report.gap = core::Gap::Owner;
        }
    }
    if (!any_pid) {
        report.exit_code = core::kExitPermission;
        report.error = output::ErrorInfo{"permission_denied", "无法解析加载该模块的进程"};
        report.unattributed_records = report.holders.size();
        report.holders.clear();
        report.holder_count = 0;
        return report;
    }

    report.exit_code = core::kExitOk;
    return report;
}

output::QueryResult exec_udp(const GlobalOptions& opts) {
    output::QueryResult report;
    report.kind = output::QueryKind::Udp;
    report.command = "udp";

    if (opts.port_text.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少端口"};
        return report;
    }

    const auto parsed = core::parse_port(opts.port_text);
    if (!parsed.ok) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{parsed.error_code, parsed.error_message};
        return report;
    }
    report.port = parsed.port;

    const auto snap = core::take_udp_snapshot(parsed.port);
    report.platform = snap.platform;
    report.gap = snap.gap;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        return report;
    }

    report.udp_holders = snap.holders;
    report.holder_count = static_cast<int>(report.udp_holders.size());
    if (report.udp_holders.empty()) {
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"no_holder",
                                         "没有进程占用 UDP 端口 " + std::to_string(parsed.port)};
        return report;
    }

    bool any_pid = false;
    for (const auto& h : report.udp_holders) {
        if (h.pid != 0) {
            any_pid = true;
        } else {
            report.gap = core::Gap::Owner;
        }
    }
    if (!any_pid) {
        report.exit_code = core::kExitPermission;
        report.error = output::ErrorInfo{"permission_denied", "无法解析占用该 UDP 端口的进程"};
        report.unattributed_records = report.udp_holders.size();
        report.udp_holders.clear();
        report.holder_count = 0;
        return report;
    }

    report.exit_code = core::kExitOk;
    return report;
}

output::QueryResult exec_socket(const GlobalOptions& opts) {
    output::QueryResult report;
    report.kind = output::QueryKind::Socket;
    report.command = "socket";

    if (opts.pid_text.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少 PID"};
        return report;
    }

    const auto parsed = core::parse_pid(opts.pid_text);
    if (!parsed.ok) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{parsed.error_code, parsed.error_message};
        return report;
    }
    report.pid = parsed.pid;

    const auto snap = core::take_socket_snapshot(parsed.pid);
    report.platform = snap.platform;
    report.gap = snap.gap;
    report.process_name = snap.name;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        return report;
    }

    report.sockets = snap.sockets;
    report.socket_count = static_cast<int>(report.sockets.size());
    if (report.sockets.empty()) {
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"no_socket",
                                         "进程 " + std::to_string(parsed.pid) + " 没有可见的 TCP/UDP 端点"};
        return report;
    }
    report.exit_code = core::kExitOk;
    return report;
}

output::QueryResult exec_files(const GlobalOptions& opts) {
    output::QueryResult report;
    report.kind = output::QueryKind::Files;
    report.command = "files";

    if (opts.pid_text.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少 PID"};
        return report;
    }

    const auto parsed = core::parse_pid(opts.pid_text);
    if (!parsed.ok) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{parsed.error_code, parsed.error_message};
        return report;
    }
    report.pid = parsed.pid;

    const auto snap = core::take_files_snapshot(parsed.pid);
    report.platform = snap.platform;
    report.gap = snap.gap;
    report.process_name = snap.name;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        report.files.clear();
        return report;
    }

    report.files = snap.files;
    if (report.files.empty()) {
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"no_file",
                                         "进程 " + std::to_string(parsed.pid) + " 没有可列出的文件或目录"};
        return report;
    }
    report.exit_code = core::kExitOk;
    return report;
}

output::QueryResult exec_maps(const GlobalOptions& opts, core::MapsSnapshot (*query)(std::uint32_t)) {
    output::QueryResult report;
    report.kind = output::QueryKind::Maps;
    report.command = "maps";
    if (!opts.port_text.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "maps 不接受额外位置参数"};
        return report;
    }
    if (opts.pid_text.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少 PID"};
        return report;
    }
    const auto parsed = core::parse_pid(opts.pid_text);
    if (!parsed.ok) {
        report.exit_code = core::kExitInvalid;
        report.error = output::ErrorInfo{parsed.error_code, parsed.error_message};
        return report;
    }
    report.pid = parsed.pid;
    auto snapshot = query(parsed.pid);
    report.platform = snapshot.platform;
    report.gap = snapshot.gap;
    report.process_name = snapshot.name;
    if (!snapshot.ok) {
        report.exit_code = snapshot.exit_code;
        report.error = output::ErrorInfo{snapshot.error_code, snapshot.error_message};
        return report;
    }
    report.maps = std::move(snapshot.maps);
    if (report.maps.empty()) {
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"no_mapping", "该进程没有符合条件的文件映射"};
    }
    return report;
}

output::QueryResult exec_query(const GlobalOptions& opts) {
    if (opts.mode == QueryMode::Maps) {
        return exec_maps(opts);
    }
    if (opts.mode == QueryMode::Files) {
        return exec_files(opts);
    }
    if (opts.mode == QueryMode::Socket) {
        return exec_socket(opts);
    }
    if (opts.mode == QueryMode::File) {
        return exec_file(opts);
    }
    if (opts.mode == QueryMode::Dll) {
        return exec_dll(opts);
    }
    if (opts.mode == QueryMode::Pid) {
        return exec_pid(opts);
    }
    if (opts.mode == QueryMode::Service) {
        return exec_service(opts);
    }
    if (opts.mode == QueryMode::Udp) {
        return exec_udp(opts);
    }
    return exec_port(opts);
}

}  // namespace ownx::cli
