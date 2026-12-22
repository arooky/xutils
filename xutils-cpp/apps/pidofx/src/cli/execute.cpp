#include "execute.hpp"

#include "core/exit_codes.hpp"
#include "core/match.hpp"
#include "core/snapshot.hpp"

#include <string>

namespace pidofx::cli {

output::QueryResult exec_query(const GlobalOptions& opts, const core::SnapshotReader* reader) {
    output::QueryResult report;
    report.queries = opts.names;
    report.include_command_line = opts.command_line;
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

    const auto snap = core::take_snapshot(opts.command_line, opts.parent, reader);
    report.platform = snap.platform;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        return report;
    }

    const bool windows_names = snap.platform == "windows";
    report.processes =
        core::select_matches(snap.processes, opts.names, windows_names, opts.command_line);
    report.match_count = static_cast<int>(report.processes.size());
    if (report.processes.empty()) {
        std::string joined;
        for (std::size_t i = 0; i < opts.names.size(); ++i) {
            if (i > 0) {
                joined += ", ";
            }
            joined += opts.names[i];
        }
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"no_match", "没有匹配的进程：" + joined};
        return report;
    }

    core::read_details(report.processes, {opts.parent, opts.paths, opts.started, opts.memory});
    report.exit_code = core::kExitOk;
    return report;
}

}  // namespace pidofx::cli
