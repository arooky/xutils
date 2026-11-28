#include "cli/options.hpp"
#include "cli/watch.hpp"

#include "core/exit_codes.hpp"
#include "output/model.hpp"

#include <doctest/doctest.h>

#include <chrono>
#include <sstream>
#include <string>
#include <vector>

using proctree::cli::GlobalOptions;
using proctree::cli::WatchDeps;
using proctree::cli::run_watch;
using proctree::core::kExitOk;
using proctree::core::kExitTimeout;
using proctree::output::QueryResult;
using proctree::output::RenderOptions;

namespace {

QueryResult ok_report() {
    QueryResult r;
    r.exit_code = kExitOk;
    r.platform = "windows";
    r.query.kind = "all";
    r.query.watch = true;
    r.query.once = true;
    r.query.interval = "1s";
    r.dot = "digraph {\n}\n";
    return r;
}

}  // namespace

TEST_CASE("watch --once 不调用 sleep") {
    GlobalOptions opts;
    opts.watch = true;
    opts.once = true;
    opts.interval = std::chrono::milliseconds{1000};
    opts.interval_text = "1s";

    int sleeps = 0;
    int queries = 0;
    WatchDeps deps;
    deps.query = [&] {
        ++queries;
        return ok_report();
    };
    deps.now = [] { return std::chrono::steady_clock::time_point{}; };
    deps.sleep = [&](std::chrono::milliseconds) { ++sleeps; };
    deps.stdout_tty = [] { return false; };

    std::ostringstream out;
    std::ostringstream err;
    RenderOptions render;
    CHECK(run_watch(opts, render, out, err, deps) == kExitOk);
    CHECK(queries == 1);
    CHECK(sleeps == 0);
    CHECK(out.str().find("\x1b[2J") == std::string::npos);
}

TEST_CASE("timeout 0 在第一拍前到期退出 124") {
    GlobalOptions opts;
    opts.watch = true;
    opts.once = true;
    opts.interval = std::chrono::milliseconds{1000};
    opts.timeout = std::chrono::milliseconds{0};

    int queries = 0;
    WatchDeps deps;
    deps.query = [&] {
        ++queries;
        return ok_report();
    };
    deps.now = [] { return std::chrono::steady_clock::time_point{}; };
    deps.sleep = [](std::chrono::milliseconds) {};
    deps.stdout_tty = [] { return false; };

    std::ostringstream out;
    std::ostringstream err;
    RenderOptions render;
    CHECK(run_watch(opts, render, out, err, deps) == kExitTimeout);
    CHECK(queries == 0);
    CHECK(err.str().find("timeout") != std::string::npos);
}

TEST_CASE("注入时钟：快照慢于 timeout 则 124 且不写出第一拍") {
    GlobalOptions opts;
    opts.watch = true;
    opts.once = true;
    opts.interval = std::chrono::milliseconds{1000};
    opts.timeout = std::chrono::milliseconds{50};

    using clock = std::chrono::steady_clock;
    const auto t0 = clock::time_point{};
    std::vector<clock::time_point> times{t0, t0, t0 + std::chrono::milliseconds{100}};
    std::size_t i = 0;

    int queries = 0;
    WatchDeps deps;
    deps.query = [&] {
        ++queries;
        return ok_report();
    };
    deps.now = [&] {
        if (i < times.size()) {
            return times[i++];
        }
        return times.back();
    };
    deps.sleep = [](std::chrono::milliseconds) {};
    deps.stdout_tty = [] { return false; };

    std::ostringstream out;
    std::ostringstream err;
    RenderOptions render;
    CHECK(run_watch(opts, render, out, err, deps) == kExitTimeout);
    CHECK(queries == 1);
    CHECK(out.str().empty());
}


TEST_CASE("[watch-boundary] 最大毫秒超时不回绕") {
    GlobalOptions opts; opts.watch = true; opts.once = true;
    opts.timeout = std::chrono::milliseconds::max();
    WatchDeps deps; int queries = 0;
    deps.query = [&] { ++queries; return ok_report(); };
    deps.now = [] { return std::chrono::steady_clock::time_point{}; };
    deps.stdout_tty = [] { return false; };
    std::ostringstream out, err; RenderOptions render;
    CHECK(run_watch(opts, render, out, err, deps) == kExitOk);
    CHECK(queries == 1);
}

TEST_CASE("[watch-boundary] 输出失败立即停止轮询") {
    GlobalOptions opts; opts.watch = true; opts.once = false;
    WatchDeps deps; int queries = 0; int sleeps = 0;
    deps.query = [&] { ++queries; return ok_report(); };
    deps.stopped = [&] { return queries >= 3; }; // 旧实现也有界结束，不能挂住测试。
    deps.sleep = [&](std::chrono::milliseconds) { ++sleeps; };
    deps.stdout_tty = [] { return false; };
    std::ostringstream out, err; RenderOptions render;
    out.setstate(std::ios::badbit);
    CHECK(run_watch(opts, render, out, err, deps) == proctree::core::kExitNo);
    CHECK(queries == 1);
    CHECK(sleeps == 0);
}
