#include "execute.hpp"

#include "core/exit_codes.hpp"
#include "core/parse.hpp"
#include "core/snapshot.hpp"

#include <string>

namespace ownx::cli {

output::QueryResult exec_query(const GlobalOptions& opts) {
    output::QueryResult report;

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
            break;
        }
    }
    if (!any_pid) {
        report.exit_code = core::kExitPermission;
        report.error = output::ErrorInfo{"permission_denied", "无法解析监听该端口的进程"};
        report.listeners.clear();
        report.listener_count = 0;
        return report;
    }

    report.exit_code = core::kExitOk;
    return report;
}

}  // namespace ownx::cli
