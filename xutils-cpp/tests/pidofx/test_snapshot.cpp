#include "core/snapshot_reader.hpp"
#include "cli/execute.hpp"
#include "output/envelope.hpp"

#include <doctest/doctest.h>
#include <nlohmann/json.hpp>

#include <cerrno>
#include <sstream>
#include <string>

#ifdef __linux__
#include <unistd.h>
#endif

#if defined(_WIN32) || defined(__linux__)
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
