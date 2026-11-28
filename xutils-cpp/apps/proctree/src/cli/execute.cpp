#include "execute.hpp"

#include "core/dot.hpp"
#include "core/exit_codes.hpp"
#include "core/show.hpp"
#include "core/snapshot.hpp"
#include "core/tree.hpp"

#include <string>

namespace proctree::cli {

output::QueryResult exec_query(const GlobalOptions& opts) {
    output::QueryResult report;
    core::Query q;
    if (opts.pid && opts.name) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "--pid 与 --name 不能同时使用"};
        return report;
    }
    if (opts.ancestors && !opts.pid && !opts.name) {
        report.exit_code = core::kExitUsage;
        report.error = output::ErrorInfo{"usage_error", "--ancestors 必须与 --pid 或 --name 一起使用"};
        return report;
    }
    report.query.ancestors = opts.ancestors;
    report.query.format = std::string(core::format_name(opts.format));
    report.query.watch = opts.watch;
    report.query.once = opts.once;
    if (opts.watch) {
        report.query.interval = opts.interval_text;
    }
    for (auto col : opts.show) {
        report.query.show.emplace_back(core::show_column_name(col));
    }
    if (opts.pid) {
        q.kind = core::QueryKind::Pid;
        q.pid = opts.pid;
        report.query.kind = "pid";
        report.query.pid = opts.pid;
    } else if (opts.name) {
        if (opts.name->empty()) {
            report.exit_code = core::kExitInvalid;
            report.error = output::ErrorInfo{"invalid_input", "--name 不能为空"};
            return report;
        }
        q.kind = core::QueryKind::Name;
        q.name = opts.name;
        report.query.kind = "name";
        report.query.name = opts.name;
    }
    q.depth = opts.depth;
    q.ancestors = opts.ancestors;

    const auto snap = core::take_snapshot();
    report.platform = snap.platform;
    if (!snap.ok) {
        report.exit_code = snap.exit_code;
        report.error = output::ErrorInfo{snap.error_code, snap.error_message};
        return report;
    }

    const bool windows = snap.platform == "windows";
    auto forest = core::build_forest(snap.processes, q, windows);
    report.warnings = forest.warnings;

    if (q.kind == core::QueryKind::Pid && !forest.found) {
        report.exit_code = core::kExitNotFound;
        report.error =
            output::ErrorInfo{"not_found", "进程不存在：" + std::to_string(*opts.pid)};
        return report;
    }
    if (q.kind == core::QueryKind::Name && !forest.found) {
        report.exit_code = core::kExitNo;
        report.error = output::ErrorInfo{"no_match", "没有匹配的进程：" + *opts.name};
        return report;
    }

    report.roots = std::move(forest.roots);
    report.process_count = forest.process_count;
    report.truncated = forest.truncated;
    const bool verbose_path = opts.quiet ? false : opts.verbose > 0;
    report.dot = core::format_dot(report.roots, opts.show, windows, verbose_path);
    report.exit_code = core::kExitOk;
    return report;
}

}  // namespace proctree::cli
