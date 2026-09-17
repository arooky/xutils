#include "core/match.hpp"

#include <doctest/doctest.h>

using pidofx::core::ProcessRecord;
using pidofx::core::name_matches;
using pidofx::core::select_matches;

namespace {

ProcessRecord rec(std::uint32_t pid, std::string name) {
    ProcessRecord r;
    r.pid = pid;
    r.name = std::move(name);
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
