#include "execute.hpp"

#include "core/content_diff.hpp"
#include "core/content_hash.hpp"
#include "core/debounce.hpp"
#include "core/diagnostics.hpp"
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
BOOL WINAPI console_handler(DWORD type) {
    if (type == CTRL_C_EVENT || type == CTRL_BREAK_EVENT) {
        g_stop.store(true);
        if (auto* w = g_watcher.load()) {
            w->request_stop();
        }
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

void install_stop_handler() {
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
    if (opts.dry_run) {
        if (!opts.quiet) {
            std::cerr << "watchfile: would run: " << core::format_command(opts.then_cmd) << '\n';
        }
        return -1;
    }
    const auto sr = core::run_command(opts.then_cmd);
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

int flush_group(std::vector<core::TimedEvent>& pending, const GlobalOptions& opts, const output::RenderOptions& render,
                const std::string& backend) {
    if (pending.empty()) {
        return -1;
    }
    const auto batch = core::make_batch(pending);
    pending.clear();

    output::EventResult ev;
    ev.time = output::format_rfc3339();
    ev.kind = batch.kind;
    ev.path = batch.path;
    ev.old_path = batch.old_path;
    ev.count = batch.count;
    ev.backend = backend;
    ev.include_hash = opts.hash;
    ev.hash = batch.hash;
    ev.include_diff = opts.diff;
    ev.has_diff = batch.has_diff;
    ev.diff = batch.diff;
    ev.diff_truncated = batch.diff_truncated;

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

    install_stop_handler();
    g_stop.store(false);
    g_watcher.store(opened.watcher.get());

    if (opts.verbose > 1 && !opts.quiet) {
        std::cerr << "watchfile: root=" << core::path_to_utf8(cfg.watch_dir)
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
        g_watcher.store(nullptr);
        return core::kExitNo;
    }

    using clock = std::chrono::steady_clock;
    const auto start = clock::now();
    std::optional<clock::time_point> deadline;
    if (opts.timeout) {
        deadline = start + *opts.timeout;
    }

    std::vector<core::TimedEvent> pending;
    clock::time_point pending_last = start;
    const std::string backend = opened.watcher->backend();
    const bool no_debounce = opts.debounce.count() <= 0;
    core::HashFilter hash_filter;
    core::DiffStore diff_store;
    if (opts.diff) {
        core::observe("seed-begin");
        diff_store.seed(cfg);
        core::observe("seed-end", 0, static_cast<std::int64_t>(diff_store.last.size()));
    }

    if (opts.initial) {
        std::optional<int> code;
        const int rc = invoke_then(opts, render, code);
        if (rc >= 0) {
            g_watcher.store(nullptr);
            return rc;
        }
        if (opts.once && code && *code != 0) {
            emit_fail(render, "then_failed", "--then 命令退出码 " + std::to_string(*code));
            g_watcher.store(nullptr);
            return core::kExitNo;
        }
        if (!output::flush_standard_streams()) {
            g_watcher.store(nullptr);
            return core::kExitNo;
        }
    }

    while (true) {
        if (g_stop.load()) {
            const int rc = flush_group(pending, opts, render, backend);
            g_watcher.store(nullptr);
            return rc >= 0 ? rc : core::kExitOk;
        }

        const auto now = clock::now();
        auto wait = std::chrono::milliseconds{24 * 60 * 60 * 1000};
        bool timed_out = false;
        if (deadline) {
            if (now >= *deadline) {
                timed_out = true;
                wait = std::chrono::milliseconds{0};
            } else {
                wait = std::chrono::duration_cast<std::chrono::milliseconds>(*deadline - now);
                if (wait.count() < 0) {
                    wait = std::chrono::milliseconds{0};
                }
            }
        }

        if (!pending.empty() && !no_debounce && !timed_out) {
            const auto quiet = std::chrono::duration_cast<std::chrono::milliseconds>(now - pending_last);
            if (quiet >= opts.debounce) {
                const int rc = flush_group(pending, opts, render, backend);
                if (rc >= 0) {
                    g_watcher.store(nullptr);
                    return rc;
                }
                continue;
            }
            const auto remain = opts.debounce - quiet;
            if (remain < wait) {
                wait = remain;
            }
        }

        if (timed_out) {
            if (!pending.empty()) {
                const int rc = flush_group(pending, opts, render, backend);
                g_watcher.store(nullptr);
                return rc >= 0 ? rc : core::kExitOk;
            }
            emit_fail(render, "timeout", "等待文件变化超时");
            g_watcher.store(nullptr);
            return core::kExitTimeout;
        }

        auto wr = opened.watcher->wait(wait);
        if (wr.stopped || g_stop.load()) {
            const int rc = flush_group(pending, opts, render, backend);
            g_watcher.store(nullptr);
            return rc >= 0 ? rc : core::kExitOk;
        }
        if (wr.permission_denied) {
            emit_fail(render, "permission_denied",
                      wr.gone_message.empty() ? "权限不足，无法读取监视根" : wr.gone_message);
            g_watcher.store(nullptr);
            return core::kExitPermission;
        }
        if (wr.watch_gone) {
            pending.push_back(core::TimedEvent{0, core::EventKind::Deleted, opts.path, std::nullopt});
            (void)flush_group(pending, opts, render, backend);
            if (!output::flush_standard_streams()) {
                g_watcher.store(nullptr);
                return core::kExitNotFound;
            }
            emit_fail(render, "watch_gone", wr.gone_message.empty() ? "监视目录已失效" : wr.gone_message);
            g_watcher.store(nullptr);
            return core::kExitNotFound;
        }

        const auto recv = clock::now();
        for (const auto& e : wr.events) {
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
            te.path = e.path;
            te.old_path = e.old_path;
            if (opts.hash) {
                te.hash = std::move(hex);
            }
            if (opts.diff && e.kind != core::EventKind::Overflow) {
                if (auto d = diff_store.capture(e, cfg.watch_dir)) {
                    te.has_diff = true;
                    te.diff = std::move(d->text);
                    te.diff_truncated = d->truncated;
                }
            }
            if (no_debounce) {
                pending = {te};
                const int rc = flush_group(pending, opts, render, backend);
                if (rc >= 0) {
                    g_watcher.store(nullptr);
                    return rc;
                }
            } else {
                pending.push_back(std::move(te));
                pending_last = recv;
            }
        }
    }
#endif
}

}  // namespace watchfile::cli
