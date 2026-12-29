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
    const auto snap = take_snapshot(false, true);
    REQUIRE(snap.ok);
    const auto it = std::find_if(snap.processes.begin(), snap.processes.end(),
                                 [&](const auto& row) { return row.pid == self; });
    REQUIRE(it != snap.processes.end());
    CHECK(it->is_query_process);
    CHECK(std::count_if(snap.processes.begin(), snap.processes.end(),
                        [](const auto& row) { return row.is_query_process; }) == 1);
    CHECK(it->command_line.empty());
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
