#include "execute.hpp"

#include "core/exit_codes.hpp"
#include "core/match.hpp"
#include "core/snapshot.hpp"

#include <string>

namespace pidofx::cli {

output::QueryResult exec_query(const GlobalOptions& opts, const core::SnapshotReader* reader) {
    output::QueryResult report;
    report.include_command_line = opts.show_command_line && (opts.json || !opts.quiet);
    report.hide_queries = opts.command_line && !report.include_command_line;
    if (!report.hide_queries) report.queries = opts.names;
    report.include_parent = opts.parent;
    report.include_diagnostics = opts.diagnostics;
    report.include_paths = opts.paths;
    report.include_started = opts.started;
    report.include_memory = opts.memory;

    if (opts.diagnostics && !opts.parent) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "--diagnostics 需要同时指定 --parent"};
        return report;
    }
    if (opts.names.empty()) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "缺少进程名"};
        return report;
    }
    for (const auto& n : opts.names) {
        if (n.empty()) {
            report.exit_code = core::kExitInvalid;
            report.error = output::ErrorInfo{"invalid_input", "进程名不能为空"};
            return report;
        }
    }

    auto snap = core::take_snapshot(opts.parent, reader);
    report.platform = snap.platform;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        return report;
    }

    auto load_lines = [&](std::vector<core::ProcessRecord>& rows) {
        const auto coverage = core::read_command_lines(rows, report.include_command_line, reader);
        report.command_line_unavailable = coverage.unavailable;
        if (coverage.exit_code == core::kExitOk) return true;
        report.exit_code = coverage.exit_code;
        report.error = coverage.exit_code == core::kExitPermission
            ? output::ErrorInfo{"permission_denied", "权限不足，无法查询命令行"}
            : output::ErrorInfo{"io_error", "命令行查询失败，无法判断完整结果"};
        return false;
    };
    if (opts.command_line && !load_lines(snap.processes)) return report;

    const bool windows_names = snap.platform == "windows";
    report.processes =
        core::select_matches(snap.processes, opts.names, windows_names, opts.command_line);
    if (!opts.command_line && report.include_command_line && !load_lines(report.processes)) {
        report.processes.clear();
        return report;
    }
    if (!report.include_command_line) {
        for (auto& p : report.processes) p.command_line.reset();
    }
    report.match_count = static_cast<int>(report.processes.size());
    if (report.processes.empty()) {
        std::string message = "可见范围内没有匹配的进程";
        if (report.command_line_unavailable.value_or(0) > 0)
            message += "，有 " + std::to_string(*report.command_line_unavailable) + " 个进程的命令行无法读取";
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"no_match", std::move(message)};
        return report;
    }

    core::read_details(report.processes, {opts.parent, opts.paths, opts.started, opts.memory});
    report.exit_code = core::kExitOk;
    return report;
}

}  // namespace pidofx::cli
