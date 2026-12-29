#include "execute.hpp"

#include "core/dot.hpp"
#include "core/exit_codes.hpp"
#include "core/show.hpp"
#include "core/snapshot_probe.hpp"
#include "core/tree.hpp"

#include <string>
#include <unordered_map>

namespace proctree::cli {

output::QueryResult exec_query(const GlobalOptions& opts, core::SnapshotProbe* probe) {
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

    report.minimal = opts.json && !opts.full;
    report.diagnostics = opts.diagnostics;
    const bool verbose_path = !report.minimal && !opts.quiet && opts.verbose > 0;
    auto& fields = report.fields;
    if (opts.json && opts.full) {
        fields = {.path = true, .memory = true, .user = true, .machine_details = true};
    } else if (opts.json || !opts.quiet) {
        fields.path = verbose_path;
        for (const auto col : opts.show) {
            switch (col) {
                case core::ShowColumn::Path: fields.path = true; break;
                case core::ShowColumn::Memory: fields.memory = true; break;
                case core::ShowColumn::User: fields.user = true; break;
            }
        }
    }
    const bool deferred = (q.kind != core::QueryKind::All || q.depth.has_value()) &&
                          (fields.path || fields.user || fields.memory || fields.machine_details);
    const auto snap = core::take_snapshot(fields, probe, deferred);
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

    if (deferred) {
        // 同名根可以共享祖先或子树。同一拍中每个可见 PID 只读一次详情。
        std::unordered_map<std::uint32_t, const core::ProcessRecord*> seen;
        std::vector<core::TreeNode*> pending;
        for (auto& root : forest.roots) pending.push_back(&root);
        while (!pending.empty()) {
            auto* node = pending.back();
            pending.pop_back();
            for (auto& child : node->children) pending.push_back(&child);
            auto& proc = node->proc;
            if (q.kind == core::QueryKind::Name || q.ancestors) {
                const auto [prior, first] = seen.emplace(proc.pid, &proc);
                if (!first) {
                    proc = *prior->second;
                    continue;
                }
            }
            core::read_visible_details(snap, fields, proc, probe);
        }
    }

    report.roots = std::move(forest.roots);
    report.process_count = forest.process_count;
    report.truncated = forest.truncated;
    report.target_truncated = forest.target_truncated;
    if ((opts.json && opts.full) ||
        ((opts.json || !opts.quiet) && opts.format == core::OutputFormat::Dot)) {
        if (probe) ++probe->dot;
        report.dot = core::format_dot(report.roots, opts.show, windows, verbose_path);
    }
    report.exit_code = core::kExitOk;
    return report;
}

}  // namespace proctree::cli
