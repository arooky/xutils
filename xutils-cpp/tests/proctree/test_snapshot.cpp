#include "cli/execute.hpp"
#include "cli/watch.hpp"
#include "core/snapshot.hpp"
#include "core/snapshot_probe.hpp"
#include "output/envelope.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <cerrno>
#include <sstream>
#include <string>
#ifdef __linux__
#include <fstream>
#include <sys/wait.h>
#include <unistd.h>
#endif

#if defined(_WIN32) || defined(__linux__)
namespace {
using namespace proctree;

// 先从真实系统得到一项，再让取下一项操作报告结束或中断。
void stop_after_one(core::SnapshotProbe& probe, int exit_code) {
#ifdef _WIN32
    probe.next = [exit_code](HANDLE, PROCESSENTRY32W*) -> BOOL {
        SetLastError(exit_code == 0 ? ERROR_NO_MORE_FILES :
                     exit_code == 5 ? ERROR_ACCESS_DENIED : ERROR_READ_FAULT);
        return FALSE;
    };
#else
    probe.next = [exit_code, first = true, self = std::to_string(getpid())](DIR* dir) mutable -> dirent* {
        if (first) {
            first = false;
            while (auto* ent = readdir(dir)) {
                if (self == ent->d_name) {
                    errno = EIO;  // 模拟本项留下无关错误，下次取项必须清零。
                    return ent;
                }
            }
        }
        if (exit_code != 0) errno = exit_code == 5 ? EACCES : EIO;
        return nullptr;
    };
#endif
}

TEST_CASE("[snapshot] 枚举中断丢弃首项，不能误报完成或查询未命中") {
    for (const int code : {0, 1, 5}) {
        CAPTURE(code);
        core::SnapshotProbe probe;
        stop_after_one(probe, code);
        const auto snap = core::take_snapshot({}, &probe);
        REQUIRE(probe.accepted == 1);
        CHECK(snap.ok == (code == 0));
        CHECK(snap.exit_code == code);
        if (code == 0) {
            CHECK(snap.processes.size() == 1);
            continue;
        }
        CHECK(snap.processes.empty());
        const std::string expected = code == 5 ? "permission_denied" : "io_error";
        CHECK(snap.error_code == expected);

        cli::GlobalOptions opts;
        opts.json = true;
        opts.name = "proctree-missing-query";
        stop_after_one(probe, code);
        const auto report = cli::exec_query(opts, &probe);
        CHECK(report.exit_code == code);
        CHECK(report.roots.empty());
        CHECK(report.dot.empty());
        CHECK(probe.dot == 0);
        CHECK(probe.open_process == 0);
        CHECK(probe.cmdline == 0);
        CHECK(probe.memory == 0);
        std::ostringstream out, err;
        output::RenderOptions render;
        render.json = true;
        output::write_query(out, err, report, render);
        const auto body = nlohmann::json::parse(out.str());
        CHECK(body["ok"] == false);
        CHECK(body["result"].is_null());
        CHECK(body["error"]["code"] == expected);
    }
}

TEST_CASE("[snapshot] 持续监控丢弃失败拍并用全新快照恢复") {
    cli::GlobalOptions opts;
    opts.json = true;
    opts.watch = true;
    opts.depth = 0;
    core::SnapshotProbe probe;
    stop_after_one(probe, 1);
    int ticks = 0;
    cli::WatchDeps deps;
    deps.query = [&]() {
        if (++ticks == 2) stop_after_one(probe, 0);
        return cli::exec_query(opts, &probe);
    };
    deps.stopped = [&] { return ticks >= 2; };
    deps.sleep = [](auto) {};
    output::RenderOptions render;
    render.json = true;
    std::ostringstream out, err;
    REQUIRE(cli::run_watch(opts, render, out, err, deps) == 0);
    CHECK(err.str().empty());
    CHECK(probe.dot == 0);
    std::istringstream lines(out.str());
    std::string line;
    REQUIRE(static_cast<bool>(std::getline(lines, line)));
    const auto failed = nlohmann::json::parse(line);
    CHECK(failed["error"]["code"] == "io_error");
    CHECK(failed["result"].is_null());
    REQUIRE(static_cast<bool>(std::getline(lines, line)));
    const auto success = nlohmann::json::parse(line);
    CHECK(success["ok"] == true);
    CHECK(success["result"]["process_count"] == 1);
    CHECK_FALSE(static_cast<bool>(std::getline(lines, line)));
}

TEST_CASE("[snapshot] 精简采集跳过命令行、会话及所有未选详情，显式 DOT 除外") {
    for (const std::string mode : {"base", "memory", "path", "user", "dot"}) {
        CAPTURE(mode);
        cli::GlobalOptions opts;
        opts.diagnostics = opts.json = true;
        opts.verbose = 1;
        opts.depth = 0;
#ifdef _WIN32
        opts.pid = GetCurrentProcessId();
#else
        opts.pid = static_cast<std::uint32_t>(getpid());
#endif
        if (mode == "path") opts.show = {core::ShowColumn::Path};
        if (mode == "memory") opts.show = {core::ShowColumn::Memory};
        if (mode == "user") opts.show = {core::ShowColumn::User};
        if (mode == "dot") {
            opts.format = core::OutputFormat::Dot;
            opts.quiet = true;
        }
        core::SnapshotProbe probe;
        const auto report = cli::exec_query(opts, &probe);
        REQUIRE(report.exit_code == 0);
        CHECK(probe.cmdline == 0);
        CHECK(probe.session == 0);
        CHECK(probe.wow64 == 0);
        CHECK((probe.path > 0) == (mode == "path"));
        CHECK((probe.account > 0) == (mode == "user"));
        CHECK((probe.memory > 0) == (mode == "memory"));
        CHECK((probe.dot > 0) == (mode == "dot"));
#ifdef _WIN32
        CHECK((probe.open_process > 0) == !opts.show.empty());
#else
        CHECK((probe.uid > 0) == (mode == "user"));
#endif
        std::ostringstream out, err;
        output::RenderOptions render;
        render.json = true;
        output::write_query(out, err, report, render);
        const auto result = nlohmann::json::parse(out.str()).at("result");
        CHECK(result.contains("dot") == (mode == "dot"));
        const auto& n = result.at("roots").at(0);
        CHECK(n.size() == 5 + opts.show.size());
        CHECK(n.contains("user") == (mode == "user"));
        CHECK(n.contains("memory") == (mode == "memory"));
        CHECK(n.contains(report.platform == "windows" ? "exe_path" : "exe") == (mode == "path"));
        CHECK_FALSE(n.contains("uid"));
        CHECK_FALSE(n.contains("cmdline"));
        CHECK(n.at("field_status").at("cmdline") ==
              (report.platform == "windows" ? "not_applicable" : "not_requested"));
    }
}

#ifdef __linux__
TEST_CASE("[snapshot] Linux 命令行区分 EOF、打开失败、读取失败和实际内容") {
    for (const std::string path : {"/dev/null", "/proc/self/no-such-entry", "/proc/self", "/proc/self/cmdline"}) {
        CAPTURE(path);
        core::SnapshotProbe probe;
        stop_after_one(probe, 0);
        probe.cmdline_path = [&](std::uint32_t) { return path; };
        cli::GlobalOptions opts;
        opts.full = opts.json = opts.diagnostics = true;
        const auto report = cli::exec_query(opts, &probe);
        REQUIRE(report.exit_code == 0);
        REQUIRE(probe.cmdline == 1);
        std::ostringstream out, err;
        output::RenderOptions render;
        render.json = true;
        output::write_query(out, err, report, render);
        const auto root = nlohmann::json::parse(out.str()).at("result").at("roots").at(0);
        const auto& value = root.at("cmdline");
        const auto& status = root.at("field_status").at("cmdline");
        if (path == "/dev/null") {
            CHECK(value == "");
            CHECK(status == "empty");
        } else if (path == "/proc/self/cmdline") {
            CHECK_FALSE(value.get<std::string>().empty());
            CHECK(status == "available");
        } else {
            CHECK(value.is_null());
            CHECK(status == "unavailable");
        }
    }
}
#endif

TEST_CASE("[snapshot] 按名无匹配时不为无关进程读取详情") {
    cli::GlobalOptions opts;
    opts.name = "proctree/no-such-process/in-this-test";
    opts.full = opts.json = true;
    core::SnapshotProbe probe;
    const auto report = cli::exec_query(opts, &probe);
    REQUIRE(probe.accepted > 0);
    CHECK(report.exit_code == 1);
    CHECK(report.roots.empty());
    CHECK(probe.open_process == 0);
    CHECK(probe.path == 0);
    CHECK(probe.cmdline == 0);
    CHECK(probe.uid == 0);
    CHECK(probe.account == 0);
    CHECK(probe.memory == 0);
}

TEST_CASE("[snapshot] 进程创建时间不符合快照时放弃补读") {
    const core::SnapshotFields fields{.memory = true};
    auto snap = core::take_snapshot(fields, nullptr, true);
    REQUIRE(snap.ok);
    core::ProcessRecord target;
#ifdef _WIN32
    target.pid = GetCurrentProcessId();
    snap.snapshot_time = 0;
#else
    target.pid = static_cast<std::uint32_t>(getpid());
    REQUIRE(snap.start_ticks.contains(target.pid));
    ++snap.start_ticks.at(target.pid);
#endif
    core::SnapshotProbe probe;
    core::read_visible_details(snap, fields, target, &probe);
    CHECK_FALSE(target.memory.has_value());
    CHECK(probe.memory == 0);
}

#ifdef __linux__
TEST_CASE("[snapshot] 同名父子出现在两棵展示树中，每拍各取一次内存") {
    std::string name;
    REQUIRE(std::getline(std::ifstream("/proc/self/comm"), name).good());
    const auto self = static_cast<std::uint32_t>(getpid());
    int fds[2];
    REQUIRE(pipe(fds) == 0);
    const auto child = fork();
    if (child == 0) {
        close(fds[1]);
        char c;
        while (read(fds[0], &c, 1) < 0 && errno == EINTR) {}
        _exit(0);
    }
    close(fds[0]);
    if (child < 0) close(fds[1]);
    REQUIRE(child > 0);
    struct ChildGuard {
        int writer;
        pid_t pid;
        ~ChildGuard() {
            close(writer);
            while (waitpid(pid, nullptr, 0) < 0 && errno == EINTR) {}
        }
    } guard{fds[1], child};
    core::SnapshotProbe probe;
    probe.next = [a = std::to_string(self), b = std::to_string(child)](DIR* dir) -> dirent* {
        while (auto* entry = readdir(dir)) {
            if (entry->d_name == a || entry->d_name == b) return entry;
        }
        return nullptr;
    };
    cli::GlobalOptions opts;
    opts.name = name;
    opts.show = {core::ShowColumn::Memory};
    const auto report = cli::exec_query(opts, &probe);
    REQUIRE(report.exit_code == 0);
    REQUIRE(report.roots.size() == 2);
    CHECK(report.process_count == 3);
    CHECK(probe.memory == 2);
    const auto& parent = report.roots[report.roots[0].proc.pid == self ? 0 : 1];
    const auto& copy = report.roots[report.roots[0].proc.pid == self ? 1 : 0];
    REQUIRE(parent.children.size() == 1);
    REQUIRE(copy.proc.memory.has_value());
    CHECK(parent.children.front().proc.pid == copy.proc.pid);
    CHECK(parent.children.front().proc.memory == copy.proc.memory);
}
#endif

TEST_CASE("[snapshot] 真实采集按输出所需字段执行，JSON 保持完整") {
    for (const std::string mode : {"tree", "quiet", "verbose", "memory", "user", "dot", "dot-only", "json", "json-quiet"}) {
        CAPTURE(mode);
        cli::GlobalOptions opts;
#ifdef _WIN32
        opts.pid = GetCurrentProcessId();
#else
        opts.pid = static_cast<std::uint32_t>(getpid());
#endif
        opts.depth = 0;
        opts.full = opts.json = mode == "json" || mode == "json-quiet";
        opts.quiet = mode == "quiet" || mode == "json-quiet";
        opts.verbose = mode == "verbose" || opts.quiet ? 1 : 0;
        if (mode == "dot" || mode == "dot-only" || opts.quiet) opts.format = core::OutputFormat::Dot;
        if (mode == "memory") opts.show = {core::ShowColumn::Memory};
        if (mode == "user") opts.show = {core::ShowColumn::User};
        if (mode == "dot") opts.show = {core::ShowColumn::Path};
        if (opts.quiet) opts.show = {core::ShowColumn::Path, core::ShowColumn::Memory, core::ShowColumn::User};

        core::SnapshotProbe probe;
        const auto report = cli::exec_query(opts, &probe);
        REQUIRE(report.exit_code == 0);
        REQUIRE(report.roots.size() == 1);
        CHECK(report.roots.front().proc.pid == *opts.pid);
        CHECK(probe.accepted > 0);
        const bool path = mode == "verbose" || mode == "dot" || opts.json;
        const bool memory = mode == "memory" || opts.json;
        const bool user = mode == "user" || opts.json;
        const bool dot = mode == "dot" || mode == "dot-only" || opts.json;
        CHECK(probe.path == (path ? 1u : 0u));
        CHECK(probe.memory == (memory ? 1u : 0u));
        CHECK(probe.account == (user ? 1u : 0u));
        CHECK(probe.dot == (dot ? 1 : 0));
        CHECK(report.dot.empty() == !dot);
#ifdef _WIN32
        CHECK(probe.open_process == ((path || memory || user) ? 1u : 0u));
        CHECK((probe.session > 0) == opts.json);
        CHECK(probe.wow64 == (opts.json ? 1u : 0u));
#else
        CHECK(probe.uid == (user ? 1u : 0u));
        CHECK(probe.cmdline == (opts.json ? 1u : 0u));
#endif
        if (opts.json) {
            std::ostringstream out, err;
            output::RenderOptions render;
            render.json = true;
            render.quiet = opts.quiet;
            output::write_query(out, err, report, render);
            const auto result = nlohmann::json::parse(out.str()).at("result");
            CHECK(result.at("dot").get<std::string>().starts_with("digraph"));
            const auto& root = result.at("roots").at(0);
            for (const auto* key : {"uid", "cmdline", "exe", "exe_path", "memory", "user",
                                    "state", "thread_count", "session_id", "wow64"}) {
                CHECK(root.contains(key));
            }
        }
    }
}

}  // namespace
#endif
