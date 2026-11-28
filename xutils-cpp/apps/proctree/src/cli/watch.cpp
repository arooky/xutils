#include "watch.hpp"

#include "execute.hpp"

#include "core/exit_codes.hpp"
#include "output/envelope.hpp"

#include <functional>
#include <optional>
#include <thread>

#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

namespace proctree::cli {
namespace {

bool default_stdout_tty() {
#ifdef _WIN32
    return _isatty(_fileno(stdout)) != 0;
#else
    return isatty(STDOUT_FILENO) != 0;
#endif
}

void default_sleep(std::chrono::milliseconds duration, const std::function<bool()>& stopped) {
    auto remain = duration;
    while (remain > std::chrono::milliseconds{0} && !(stopped && stopped())) {
        const auto chunk =
            remain > std::chrono::milliseconds{50} ? std::chrono::milliseconds{50} : remain;
        std::this_thread::sleep_for(chunk);
        remain -= chunk;
    }
}

}  // namespace

int run_watch(const GlobalOptions& opts, const output::RenderOptions& render, std::ostream& out,
              std::ostream& err, WatchDeps deps) {
    WatchDeps d = std::move(deps);
    if (!d.query) {
        d.query = [&opts]() { return exec_query(opts); };
    }
    if (!d.now) {
        d.now = [] { return std::chrono::steady_clock::now(); };
    }
    if (!d.stdout_tty) {
        d.stdout_tty = default_stdout_tty;
    }
    if (!d.sleep) {
        d.sleep = [&d](std::chrono::milliseconds ms) { default_sleep(ms, d.stopped); };
    }

    const auto t0 = d.now();
    // 比较已过去的毫秒，避免把最大合法毫秒值转换成时钟刻度时溢出。
    const auto expired = [&]() {
        return opts.timeout &&
               std::chrono::duration_cast<std::chrono::milliseconds>(d.now() - t0) >=
                   *opts.timeout;
    };

    output::RenderOptions tick_render = render;
    tick_render.jsonl = opts.json && opts.watch;

    const auto timed_out = [&]() {
        if (opts.json) {
            output::write_error_envelope(out, "timeout", "--watch --once --timeout 到期仍未完成第一拍",
                                         tick_render.jsonl);
        } else {
            err << "proctree: --watch --once --timeout 到期仍未完成第一拍\n";
        }
        return core::kExitTimeout;
    };

    bool emitted = false;
    for (;;) {
        if (d.stopped && d.stopped()) {
            return core::kExitOk;
        }
        if (!emitted && expired()) {
            return timed_out();
        }

        auto report = d.query();
        if (!emitted && expired()) {
            return timed_out();
        }

        if (!opts.json && d.stdout_tty && d.stdout_tty()) {
            out << "\x1b[2J\x1b[H";
        }
        output::write_query(out, err, report, tick_render);
        out.flush();
        err.flush();
        if (!out || !err) {
            return core::kExitNo;
        }
        emitted = true;

        if (opts.once) {
            return report.exit_code;
        }
        if (d.stopped && d.stopped()) {
            return core::kExitOk;
        }
        d.sleep(opts.interval);
    }
}

}  // namespace proctree::cli
