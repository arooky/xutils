#include "core/snapshot_reader.hpp"
#include "cli/execute.hpp"
#include "output/envelope.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <algorithm>
#include <cerrno>
#include <limits>
#include <sstream>
#include <string>

#ifdef __linux__
#include <unistd.h>
#endif

#if defined(_WIN32) || defined(__linux__)
TEST_CASE("枚举只读匹配所需信息，按去重后的命中列表补取可选字段") {
    using namespace pidofx::core;
#ifdef _WIN32
    const auto self = GetCurrentProcessId();
#else
    const auto self = static_cast<std::uint32_t>(getpid());
#endif
    const auto snap = take_snapshot(true);
    REQUIRE(snap.ok);
    const auto it = std::find_if(snap.processes.begin(), snap.processes.end(),
                                 [&](const auto& row) { return row.pid == self; });
    REQUIRE(it != snap.processes.end());
    CHECK(it->is_query_process);
    CHECK(std::count_if(snap.processes.begin(), snap.processes.end(),
                        [](const auto& row) { return row.is_query_process; }) == 1);
    CHECK_FALSE(it->command_line.has_value());
    CHECK(it->exe_path.empty());
    CHECK(it->started_at.empty());
    CHECK_FALSE(it->rss_bytes.has_value());
#ifdef _WIN32
    CHECK(it->ppid_available);  // Toolhelp 已提供，无须另开进程。
#else
    CHECK_FALSE(it->ppid_available);
#endif

    auto hits = select_matches({*it, *it}, {it->name, it->name}, snap.platform == "windows");
    REQUIRE(hits.size() == 1);
    read_details(hits, {true, false, false, false});
    CHECK(hits[0].ppid_available);
    CHECK(hits[0].exe_path.empty());
    CHECK(hits[0].started_at.empty());
    CHECK_FALSE(hits[0].rss_bytes.has_value());

    ProcessRecord gone;
    gone.pid = (std::numeric_limits<std::uint32_t>::max)();
    gone.name = "gone";
    hits.push_back(gone);
    read_details(hits, {true, true, true, true});
    REQUIRE(hits.size() == 2);
    CHECK_FALSE(hits[0].exe_path.empty());
    CHECK_FALSE(hits[0].started_at.empty());
    REQUIRE(hits[0].rss_bytes.has_value());
    CHECK(*hits[0].rss_bytes > 0);
    CHECK(hits[1].name == "gone");
    CHECK_FALSE(hits[1].ppid_available);
    CHECK(hits[1].exe_path.empty());
    CHECK(hits[1].started_at.empty());
    CHECK_FALSE(hits[1].rss_bytes.has_value());
}

TEST_CASE("进程枚举在真实记录后结束、权限拒绝或中断") {
    using namespace pidofx;
    for (const int expected : {0, 1, 5}) {
        CAPTURE(expected);
        bool found_self = false;
        bool finished = false;
        core::SnapshotReader reader;
#ifdef _WIN32
        reader.next = [&](HANDLE handle, PROCESSENTRY32W* entry) -> BOOL {
            if (!found_self) {
                while (Process32NextW(handle, entry)) {
                    if (entry->th32ProcessID == GetCurrentProcessId()) {
                        found_self = true;
                        // 可读的 0 不能标记为不可用。
                        entry->th32ParentProcessID = 0;
                        return TRUE;
                    }
                }
            }
            finished = true;
            SetLastError(expected == 0 ? ERROR_NO_MORE_FILES : expected == 5 ? ERROR_ACCESS_DENIED : ERROR_READ_FAULT);
            return FALSE;
        };
#else
        const std::string self = std::to_string(getpid());
        bool cleared = true;
        reader.next = [&](DIR* dir) -> dirent* {
            cleared = cleared && errno == 0;
            if (!found_self) {
                while (auto* ent = readdir(dir)) {
                    if (ent->d_name == self) {
                        found_self = true;
                        errno = EIO;  // 残留错误不能影响下一次正常结束。
                        return ent;
                    }
                }
            }
            finished = true;
            if (expected != 0) {
                errno = expected == 5 ? EACCES : EIO;
            }
            return nullptr;
        };
#endif
        cli::GlobalOptions options;
        options.names = {"pidofx_tests"};
        options.parent = true;
        options.diagnostics = true;
        const auto report = cli::exec_query(options, &reader);
        REQUIRE(found_self);
        REQUIRE(finished);
#ifdef __linux__
        CHECK(cleared);
#endif
        CHECK(report.exit_code == expected);
        std::ostringstream human, diagnostic, machine, json_diagnostic;
        output::write_query(human, diagnostic, report, {});
        output::RenderOptions json;
        json.json = true;
        output::write_query(machine, json_diagnostic, report, json);
        const auto body = nlohmann::json::parse(machine.str());
        CHECK(json_diagnostic.str().empty());
        if (expected == 0) {
            REQUIRE(report.match_count == 1);
            CHECK(diagnostic.str().empty());
            CHECK(body["ok"] == true);
            CHECK(body["result"]["processes"][0]["ppid_status"] == "available");
#ifdef _WIN32
            CHECK(body["result"]["processes"][0]["ppid"] == 0);
#else
            CHECK(body["result"]["processes"][0]["ppid"] == getppid());
#endif
        } else {
            CHECK(report.processes.empty());
            CHECK(human.str().empty());
            CHECK(diagnostic.str().find("进程枚举中断") != std::string::npos);
            CHECK(body["ok"] == false);
            CHECK(body["result"].is_null());
            CHECK(body["error"]["code"] == (expected == 5 ? "permission_denied" : "io_error"));
        }
    }
}
#endif

#ifdef __linux__
TEST_CASE("父进程号解析保护零值和畸形 stat 的边界") {
    using pidofx::core::parse_ppid_from_stat;
    CHECK(parse_ppid_from_stat("42 (a)b c) R 0 42") == 0u);
    CHECK(parse_ppid_from_stat("42 (a\nb) S 123 0") == 123u);
    for (const auto* line : {"", "42 (x)", "42 (x) R", "42 (x) R -1", "42 (x) R 4294967296", "42 (x) R 23x"}) {
        CHECK_FALSE(parse_ppid_from_stat(line).has_value());
    }
}
#endif

TEST_CASE("父进程号诊断保留整数零并区分两种来源") {
    using namespace pidofx::output;
    QueryResult report;
    report.processes.resize(2);
    report.processes[0].pid = 10;
    report.processes[0].ppid_available = true;
    report.processes[1].pid = 11;
    report.include_parent = true;
    report.include_diagnostics = true;
    report.match_count = 2;

    std::ostringstream human, quiet, machine, err;
    write_query(human, err, report, {});
    CHECK(human.str() == "10\t0\tavailable\n11\t0\tunavailable\n");
    RenderOptions options;
    options.quiet = true;
    write_query(quiet, err, report, options);
    CHECK(quiet.str() == "10\n11\n");
    options.json = true;
    write_query(machine, err, report, options);
    const auto rows = nlohmann::json::parse(machine.str())["result"]["processes"];
    REQUIRE(rows.size() == 2);
    CHECK(rows[0]["ppid"] == 0);
    CHECK(rows[1]["ppid"] == 0);
    CHECK(rows[0]["ppid_status"] == "available");
    CHECK(rows[1]["ppid_status"] == "unavailable");
    CHECK(err.str().empty());
}

#if defined(_WIN32) || defined(__linux__)
TEST_CASE("部分命令行不可见和可见空串不能混淆") {
    using namespace pidofx;
    std::vector<core::ProcessRecord> rows(3);
    for (std::uint32_t i = 0; i < 3; ++i) rows[i].pid = i + 1;
    rows[2].is_query_process = true;
    core::SnapshotReader reader;
#ifdef _WIN32
    reader.command_lines = [] { return core::CommandLineTable{{{1, ""}, {3, "private"}}, 0}; };
#else
    reader.command_line_path = [](std::uint32_t pid) -> std::string {
        return pid == 1 ? "/dev/null" : "/proc/self/not-readable-for-this-test";
    };
#endif
    const auto coverage = core::read_command_lines(rows, false, &reader);
    CHECK(coverage.exit_code == 0);
    CHECK(coverage.available == 1);
    CHECK(coverage.unavailable == 1);
    REQUIRE(rows[0].command_line.has_value());
    CHECK(rows[0].command_line->empty());
    CHECK_FALSE(rows[1].command_line.has_value());
    CHECK_FALSE(rows[2].command_line.has_value());

    output::QueryResult report;
    report.include_command_line = true;
    report.command_line_unavailable = coverage.unavailable;
    report.processes.assign(rows.begin(), rows.begin() + 2);
    report.match_count = 2;
    std::ostringstream machine, quiet, warning, err;
    output::RenderOptions options;
    options.quiet = true;
    output::write_query(quiet, warning, report, options);
    CHECK(quiet.str() == "1\n2\n");
    CHECK(warning.str().find("1 个进程的命令行无法读取") != std::string::npos);
    options.json = true;
    output::write_query(machine, err, report, options);
    const auto result = nlohmann::json::parse(machine.str()).at("result");
    CHECK(result["command_line_unavailable"] == 1);
    CHECK(result["processes"][0]["command_line"] == "");
    CHECK(result["processes"][1]["command_line"].is_null());
    CHECK(err.str().empty());
}

TEST_CASE("整批命令行读取失败不是零匹配，不能因名字命中而误报成功") {
    using namespace pidofx;
    core::SnapshotReader reader;
#ifdef _WIN32
    reader.command_lines = [] { return core::CommandLineTable{{}, core::kExitNo}; };
#else
    reader.command_line_path = [](std::uint32_t) -> std::string { return "/proc/self"; };
#endif
    cli::GlobalOptions opts;
    opts.names = {"pidofx_tests"};
    opts.command_line = true;
    opts.show_command_line = true;
    const auto report = cli::exec_query(opts, &reader);
    REQUIRE(report.error);
    CHECK(report.exit_code == 1);
    CHECK(report.error->code == "io_error");
    CHECK(report.processes.empty());
#ifdef _WIN32
    reader.command_lines = [] { return core::CommandLineTable{{}, core::kExitPermission}; };
    const auto denied = cli::exec_query(opts, &reader);
    REQUIRE(denied.error);
    CHECK(denied.exit_code == 5);
    CHECK(denied.error->code == "permission_denied");
#endif
    opts.command_line = false;
    opts.show_command_line = false;
    CHECK(cli::exec_query(opts, &reader).exit_code == 0);
}

TEST_CASE("命令行文本不会把输入控制符当作字段边界或终端指令") {
    using namespace pidofx::output;
    QueryResult report;
    report.include_command_line = true;
    report.match_count = 1;
    auto& row = report.processes.emplace_back();
    row.pid = 53;
    row.name = "name\n";
    row.command_line = "中文\t\r\n\x1b[2J";
    std::ostringstream human, machine, err;
    RenderOptions options;
    options.verbose = 1;
    options.no_color = true;
    write_query(human, err, report, options);
    CHECK(human.str() == "53\tname\\n\t中文\\t\\r\\n\\x1b[2J\n");
    options.json = true;
    write_query(machine, err, report, options);
    const auto result = nlohmann::json::parse(machine.str()).at("result");
    CHECK(result["processes"][0]["command_line"] == *row.command_line);
}
#endif
