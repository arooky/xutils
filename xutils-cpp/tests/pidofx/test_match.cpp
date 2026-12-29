#include "core/match.hpp"

#include <doctest/doctest.h>

#include <optional>

using pidofx::core::ProcessRecord;
using pidofx::core::command_line_matches;
using pidofx::core::name_matches;
using pidofx::core::select_matches;

namespace {

ProcessRecord rec(std::uint32_t pid, std::string name, std::string command_line = {}, std::uint32_t ppid = 0,
                  std::string exe_path = {}, std::string started_at = {},
                  std::optional<std::uint64_t> rss_bytes = std::nullopt) {
    ProcessRecord r;
    r.pid = pid;
    r.ppid = ppid;
    r.name = std::move(name);
    r.command_line = std::move(command_line);
    r.exe_path = std::move(exe_path);
    r.started_at = std::move(started_at);
    r.rss_bytes = rss_bytes;
    return r;
}

}  // namespace

TEST_CASE("name_matches Windows 忽略大小写且可省略 .exe") {
    CHECK(name_matches("explorer.exe", "explorer", true));
    CHECK(name_matches("Explorer.EXE", "EXPLORER.EXE", true));
    CHECK(name_matches("notepad.exe", "notepad.exe", true));
    CHECK_FALSE(name_matches("notepad.exe", "note", true));
}

TEST_CASE("name_matches Linux 精确匹配 comm") {
    CHECK(name_matches("bash", "bash", false));
    CHECK_FALSE(name_matches("bash", "Bash", false));
    CHECK_FALSE(name_matches("bash", "bash.exe", false));
}

TEST_CASE("select_matches 多查询并集且按 pid 升序去重") {
    const std::vector<ProcessRecord> rows{rec(30, "b.exe"), rec(10, "a.exe"), rec(20, "a.exe"), rec(10, "a.exe")};
    const auto hits = select_matches(rows, {"A", "b"}, true);
    REQUIRE(hits.size() == 3);
    CHECK(hits[0].pid == 10);
    CHECK(hits[1].pid == 20);
    CHECK(hits[2].pid == 30);
}

TEST_CASE("select_matches 零匹配为空") {
    const std::vector<ProcessRecord> rows{rec(1, "init")};
    const auto hits = select_matches(rows, {"no-such"}, false);
    CHECK(hits.empty());
}

TEST_CASE("command_line_matches Windows ASCII 大小写不敏感子串") {
    CHECK(command_line_matches("C:\\App\\python.exe script.py", "SCRIPT.PY", true));
    CHECK(command_line_matches("notepad.exe foo.txt", "foo", true));
    CHECK_FALSE(command_line_matches("notepad.exe foo.txt", "bar", true));
    CHECK_FALSE(command_line_matches("", "foo", true));
}

TEST_CASE("command_line_matches Linux 大小写敏感子串") {
    CHECK(command_line_matches("/usr/bin/python3 script.py", "script.py", false));
    CHECK_FALSE(command_line_matches("/usr/bin/python3 script.py", "SCRIPT.PY", false));
    CHECK_FALSE(command_line_matches("", "python", false));
}

TEST_CASE("select_matches 无 match_command_line 不按 cmdline 命中") {
    const std::vector<ProcessRecord> rows{rec(9, "python.exe", "python.exe unique-token-xyz")};
    const auto hits = select_matches(rows, {"unique-token-xyz"}, true, false);
    CHECK(hits.empty());
}

TEST_CASE("select_matches 有 match_command_line 名字或子串并集") {
    const std::vector<ProcessRecord> rows{rec(2, "python.exe", "python.exe unique-token-xyz"),
                                          rec(1, "pidofx.exe", "pidofx.exe --help")};
    const auto hits = select_matches(rows, {"unique-token-xyz", "pidofx"}, true, true);
    REQUIRE(hits.size() == 2);
    CHECK(hits[0].pid == 1);
    CHECK(hits[1].pid == 2);
}

TEST_CASE("查询进程只按名命中，其他同名进程仍可按命令行命中") {
    auto self = rec(8, "pidofx.exe", "pidofx.exe --command-line marker");
    self.is_query_process = true;
    const std::vector<ProcessRecord> rows{self, rec(9, "pidofx.exe", "pidofx.exe marker")};
    const auto hits = select_matches(rows, {"marker"}, true, true);
    REQUIRE(hits.size() == 1);
    CHECK(hits.front().pid == 9);
    const auto both = select_matches(rows, {"marker", "PIDOFX"}, true, true);
    REQUIRE(both.size() == 2);
    CHECK(both.front().pid == 8);
    CHECK(both.front().command_line == self.command_line);
}

TEST_CASE("select_matches 透传 ppid 且不按父进程过滤") {
    const std::vector<ProcessRecord> rows{rec(20, "child.exe", {}, 10), rec(10, "parent.exe", {}, 1)};
    const auto hits = select_matches(rows, {"child"}, true);
    REQUIRE(hits.size() == 1);
    CHECK(hits[0].pid == 20);
    CHECK(hits[0].ppid == 10);
}

TEST_CASE("select_matches 透传 exe_path 且不按路径过滤") {
    const std::vector<ProcessRecord> rows{rec(20, "child.exe", {}, 10, "C:\\bin\\child.exe"),
                                          rec(10, "parent.exe", {}, 1, "C:\\bin\\parent.exe")};
    const auto hits = select_matches(rows, {"child"}, true);
    REQUIRE(hits.size() == 1);
    CHECK(hits[0].pid == 20);
    CHECK(hits[0].exe_path == "C:\\bin\\child.exe");
}

TEST_CASE("select_matches 透传 started_at 且不按启动时刻过滤") {
    const std::vector<ProcessRecord> rows{rec(20, "child.exe", {}, 10, {}, "2026-09-20T05:12:34Z"),
                                          rec(10, "parent.exe", {}, 1, {}, "2020-01-01T00:00:00Z")};
    const auto hits = select_matches(rows, {"child"}, true);
    REQUIRE(hits.size() == 1);
    CHECK(hits[0].pid == 20);
    CHECK(hits[0].started_at == "2026-09-20T05:12:34Z");
}

TEST_CASE("select_matches 透传 rss_bytes 且不按内存过滤") {
    const std::vector<ProcessRecord> rows{rec(20, "child.exe", {}, 10, {}, {}, 4096),
                                          rec(10, "parent.exe", {}, 1, {}, {}, 1024)};
    const auto hits = select_matches(rows, {"child"}, true);
    REQUIRE(hits.size() == 1);
    CHECK(hits[0].pid == 20);
    REQUIRE(hits[0].rss_bytes.has_value());
    CHECK(*hits[0].rss_bytes == 4096);
}
