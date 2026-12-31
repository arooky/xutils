#include "execute.hpp"
#include "../../../../libs/display_field.hpp"

#include "core/content_diff.hpp"
#include "core/content_hash.hpp"
#include "core/debounce.hpp"
#include "core/diagnostics.hpp"
#include "core/duration.hpp"
#include "core/exit_codes.hpp"
#include "core/ext.hpp"
#include "core/fsx.hpp"
#include "core/glob.hpp"
#include "core/spawn.hpp"
#include "core/watch.hpp"
#include "output/envelope.hpp"

#include <atomic>
#include <chrono>
#include <csignal>
#include <filesystem>
#include <iostream>
#include <optional>
#include <string>
#include <system_error>
#include <utility>

#ifdef _WIN32
#ifndef NOMINMAX
#define NOMINMAX
#endif
#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#include <windows.h>
#endif

namespace watchfile::cli {
namespace {

std::atomic<core::Watcher*> g_watcher{nullptr};
std::atomic<bool> g_stop{false};

#ifdef _WIN32
// 控制台回调在独立线程运行，退出监视时应先等已取到的指针用完。
SRWLOCK g_stop_lock = SRWLOCK_INIT;

BOOL WINAPI console_handler(DWORD type) {
    if (type == CTRL_C_EVENT || type == CTRL_BREAK_EVENT) {
        g_stop.store(true);
        AcquireSRWLockShared(&g_stop_lock);
        if (auto* w = g_watcher.load()) {
            w->request_stop();
        }
        ReleaseSRWLockShared(&g_stop_lock);
        return TRUE;
    }
    return FALSE;
}
#else
void on_signal(int) {
    g_stop.store(true);
    if (auto* w = g_watcher.load()) {
        w->request_stop();
    }
}
#endif

struct StopRegistration {
    explicit StopRegistration(core::Watcher* watcher) {
        g_stop.store(false);
        g_watcher.store(watcher);
#ifdef _WIN32
        SetConsoleCtrlHandler(console_handler, TRUE);
#else
        struct sigaction sa {};
        sa.sa_handler = on_signal;
        sigemptyset(&sa.sa_mask);
        sigaction(SIGINT, &sa, nullptr);
        sigaction(SIGTERM, &sa, nullptr);
#endif
    }

    ~StopRegistration() {
#ifdef _WIN32
        AcquireSRWLockExclusive(&g_stop_lock);
        g_watcher.store(nullptr);
        ReleaseSRWLockExclusive(&g_stop_lock);
#else
        g_watcher.store(nullptr);
#endif
    }
};

void emit_fail(const output::RenderOptions& render, std::string_view code, std::string_view message) {
    if (render.json) {
        output::write_error_envelope(std::cout, code, message);
    } else {
        output::write_human_error(std::cerr, message);
    }
}

// 跑一次 --then。dry-run 只写 stderr。返回 >=0 表示应退出（找不到命令）；
// 成功 spawn 时写入 then_exit。dry-run 或未 spawn 时 then_exit 保持原值。
int invoke_then(const GlobalOptions& opts, const output::RenderOptions& render, std::optional<int>& then_exit) {
    // 停止只冲刷已有事件。命令准备期间收到的信号另在系统启动调用前复查。
    if (g_stop.load()) {
        return -1;
    }
    if (opts.dry_run) {
        if (!opts.quiet) {
            output::write_human_error(std::cerr, "would run: " + core::format_command(opts.then_cmd));
        }
        return -1;
    }
    const auto sr = core::run_command(opts.then_cmd, {render.json, &g_stop});
    if (sr.stopped) {
        return -1;
    }
    if (sr.not_found) {
        emit_fail(render, "command_not_found", sr.error.empty() ? "找不到命令" : sr.error);
        return core::kExitNotFound;
    }
    if (!sr.started) {
        emit_fail(render, "command_not_found", sr.error.empty() ? "无法启动命令" : sr.error);
        return core::kExitNotFound;
    }
    then_exit = sr.exit_code;
    return -1;
}

int flush_group(core::PendingBatch& pending, const GlobalOptions& opts, const output::RenderOptions& render,
                const std::string& backend) {
    if (pending.empty()) {
        return -1;
    }
    auto batch = pending.take();

    // 先保留整批的溢出警告，即使末条路径无法交付也要提醒重新扫描。
    if (batch.overflowed) {
        output::write_human_error(std::cerr, "监视事件可能遗漏，请重新扫描目录");
        if (!output::flush_standard_streams()) {
            return core::kExitNo;
        }
    }
    // 防抖确定了实际报告的路径。生成差异标题或启动命令前，两端必须能原样写入 JSON。
    if (render.json && (!core::valid_utf8_text(batch.path) ||
                        (batch.old_path && !core::valid_utf8_text(*batch.old_path)))) {
        emit_fail(render, "invalid_input", "事件路径含无效 UTF-8，本批未执行命令");
        return core::kExitInvalid;
    }

    output::EventResult ev;
    ev.time = output::format_rfc3339();
    ev.kind = batch.kind;
    ev.path = std::move(batch.path);
    ev.old_path = std::move(batch.old_path);
    ev.count = batch.count;
    ev.overflowed = batch.overflowed;
    ev.backend = backend;
    ev.include_hash = opts.hash;
    ev.hash = std::move(batch.hash);
    ev.include_diff = opts.diff;
    ev.diff_cache_limited = batch.diff.cache_limited;
    if (batch.diff.before && batch.diff.after && (render.json || !render.quiet)) {
        auto diff = core::unified_diff(*batch.diff.before, *batch.diff.after, ev.path,
                                       render.json ? core::DiffHeader::Machine : core::DiffHeader::Human);
        ev.has_diff = true;
        ev.diff = std::move(diff.text);
        ev.diff_truncated = diff.truncated;
    }

    if (opts.then_flag) {
        std::optional<int> code;
        const int rc = invoke_then(opts, render, code);
        if (rc >= 0) {
            return rc;
        }
        if (code) {
            ev.then_exit_code = *code;
            if (!output::write_event(std::cout, std::cerr, ev, render) || !output::flush_standard_streams()) {
                return core::kExitNo;
            }
            if (opts.once && *code != 0) {
                return core::kExitNo;
            }
            if (opts.once) {
                return core::kExitOk;
            }
            return -1;
        }
    }

    if (!output::write_event(std::cout, std::cerr, ev, render) || !output::flush_standard_streams()) {
        return core::kExitNo;
    }
    if (opts.once) {
        return core::kExitOk;
    }
    return -1;
}

}  // namespace

int exec_watch(const GlobalOptions& opts, const output::RenderOptions& render) {
#if !defined(_WIN32) && !defined(__linux__)
    emit_fail(render, "unsupported_platform", "当前平台不受支持（需要 Windows 或 Linux）");
    return core::kExitInvalid;
#else

    if (opts.path.empty()) {
        emit_fail(render, "invalid_input", "路径为空");
        return core::kExitInvalid;
    }
    if (render.json && !core::valid_utf8_text(opts.path)) {
        emit_fail(render, "invalid_input", "监视路径含无效 UTF-8");
        return core::kExitInvalid;
    }

    const auto native = core::utf8_to_path(opts.path);
    std::error_code ec;
    const auto st = std::filesystem::status(native, ec);
    if (ec == std::errc::permission_denied || ec == std::errc::operation_not_permitted) {
        emit_fail(render, "permission_denied", "权限不足：" + opts.path);
        return core::kExitPermission;
    }
    if (ec || !std::filesystem::exists(st)) {
        emit_fail(render, "not_found", "路径不存在：" + opts.path);
        return core::kExitNotFound;
    }

    core::WatchConfig cfg;
    cfg.user_path = opts.path;
    const auto abs = std::filesystem::absolute(native, ec);
    const auto root = ec ? native : abs;
    if (std::filesystem::is_directory(st)) {
        cfg.watch_dir = root;
        cfg.recursive = opts.recursive;
    } else {
        cfg.watch_dir = root.parent_path();
        if (cfg.watch_dir.empty()) {
            cfg.watch_dir = std::filesystem::current_path();
        }
        cfg.filter_utf8 = core::path_to_utf8(root.filename());
        cfg.recursive = false;
    }
    cfg.poll_interval = opts.poll;
    cfg.exclude = opts.exclude;
    cfg.verbose = render.verbose;

    auto opened = core::open_watch(cfg);
    if (!opened.watcher) {
        emit_fail(render, opened.error_code, opened.error_message);
        return opened.exit_code;
    }

    const StopRegistration stop(opened.watcher.get());

    if (opts.verbose > 1 && !opts.quiet) {
        std::cerr << "watchfile: root=" << xutils::display_field(core::path_to_utf8(cfg.watch_dir))
                  << " debounce=" << opts.debounce.count() << "ms recursive=" << (cfg.recursive ? "1" : "0")
                  << " exclude=" << opts.exclude.size() << " ext=" << opts.ext.size()
                  << " hash=" << (opts.hash ? "1" : "0")
                  << " diff=" << (opts.diff ? "1" : "0");
        if (opts.poll) {
            std::cerr << " poll=" << opts.poll->count() << "ms";
        }
        std::cerr << '\n';
    }
    if (!output::flush_standard_streams()) {
        return core::kExitNo;
    }

    using clock = std::chrono::steady_clock;
    const auto start = clock::now();

    core::PendingBatch pending;
    clock::time_point pending_last = start;
    const std::string backend = opened.watcher->backend();
    const bool no_debounce = opts.debounce.count() <= 0;
    core::HashFilter hash_filter;
    core::DiffStore diff_store;
    if (opts.diff) {
        core::observe("seed-begin");
        diff_store.seed(cfg);
        core::observe("seed-end", 0, static_cast<std::int64_t>(diff_store.snapshots().size()));
        core::observe("diff-cache", 0, static_cast<std::int64_t>(diff_store.cached_bytes()));
    }

    if (opts.initial) {
        std::optional<int> code;
        const int rc = invoke_then(opts, render, code);
        if (rc >= 0) {
            return rc;
        }
        if (opts.once && code && *code != 0) {
            emit_fail(render, "then_failed", "--then 命令退出码 " + std::to_string(*code));
            return core::kExitNo;
        }
        if (!output::flush_standard_streams()) {
            return core::kExitNo;
        }
    }

    while (true) {
        if (g_stop.load()) {
            const int rc = flush_group(pending, opts, render, backend);
            return rc >= 0 ? rc : core::kExitOk;
        }

        const auto now = clock::now();
        auto wait = opts.timeout ? core::remaining_wait(*opts.timeout, now - start) : std::chrono::hours{24};
        const bool timed_out = wait.count() == 0;

        if (!pending.empty() && !no_debounce && !timed_out) {
            const auto remain = core::remaining_wait(opts.debounce, now - pending_last);
            if (remain.count() == 0) {
                const int rc = flush_group(pending, opts, render, backend);
                if (rc >= 0) {
                    return rc;
                }
                continue;
            }
            if (remain < wait) {
                wait = remain;
            }
        }

        if (timed_out) {
            if (!pending.empty()) {
                const int rc = flush_group(pending, opts, render, backend);
                return rc >= 0 ? rc : core::kExitOk;
            }
            emit_fail(render, "timeout", "等待文件变化超时");
            return core::kExitTimeout;
        }

        auto wr = opened.watcher->wait(wait);
        if (wr.stopped || g_stop.load()) {
            g_stop.store(true);
            const int rc = flush_group(pending, opts, render, backend);
            return rc >= 0 ? rc : core::kExitOk;
        }
        if (wr.permission_denied) {
            emit_fail(render, "permission_denied",
                      wr.gone_message.empty() ? "权限不足，无法读取监视根" : wr.gone_message);
            return core::kExitPermission;
        }
        if (wr.watch_gone) {
            pending.append(core::TimedEvent{0, core::EventKind::Deleted, opts.path, std::nullopt, {}, {}});
            (void)flush_group(pending, opts, render, backend);
            if (!output::flush_standard_streams()) {
                return core::kExitNotFound;
            }
            emit_fail(render, "watch_gone", wr.gone_message.empty() ? "监视目录已失效" : wr.gone_message);
            return core::kExitNotFound;
        }

        const auto recv = clock::now();
        for (auto& e : wr.events) {
            // exclude 任一侧命中先丢掉。ext 只做词法后缀过滤，不进入 hash / diff / debounce。
            // overflow 两者都不走；watch_gone 在本循环之外。
            if (e.kind != core::EventKind::Overflow &&
                core::event_excluded(e.path, e.old_path, opts.exclude)) {
                continue;
            }
            if (e.kind != core::EventKind::Overflow &&
                !core::event_ext_allowed(e.path, e.old_path, opts.ext)) {
                continue;
            }
            std::optional<std::string> hex;
            if (opts.hash && e.kind != core::EventKind::Overflow &&
                hash_filter.should_drop(e, cfg.watch_dir, hex)) {
                continue;
            }
            core::TimedEvent te;
            te.t_ms = std::chrono::duration_cast<std::chrono::milliseconds>(recv - start).count();
            te.kind = e.kind;
            te.hash = std::move(hex);
            if (opts.diff && e.kind != core::EventKind::Overflow) {
                te.diff = diff_store.capture(e, cfg.watch_dir);
            }
            te.path = std::move(e.path);
            te.old_path = std::move(e.old_path);
            pending.append(std::move(te));
            if (no_debounce) {
                const int rc = flush_group(pending, opts, render, backend);
                if (rc >= 0) {
                    return rc;
                }
            } else {
                pending_last = recv;
                core::observe("debounce-pending", 0, static_cast<std::int64_t>(pending.count()));
            }
        }
    }
#endif
}

}  // namespace watchfile::cli
