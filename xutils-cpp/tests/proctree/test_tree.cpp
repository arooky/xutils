#include "core/tree.hpp"

#include <doctest/doctest.h>

using proctree::core::ForestResult;
using proctree::core::ProcessRecord;
using proctree::core::Query;
using proctree::core::QueryKind;
using proctree::core::build_forest;
using proctree::core::name_matches;

namespace {

ProcessRecord rec(std::uint32_t pid, std::uint32_t ppid, std::string name) {
    ProcessRecord r;
    r.pid = pid;
    r.ppid = ppid;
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

TEST_CASE("组树：父子链") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "init"), rec(10, 1, "parent"), rec(11, 10, "child")};
    Query q;
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.found);
    REQUIRE(f.roots.size() == 1);
    CHECK(f.roots[0].proc.pid == 1);
    REQUIRE(f.roots[0].children.size() == 1);
    CHECK(f.roots[0].children[0].proc.pid == 10);
    REQUIRE(f.roots[0].children[0].children.size() == 1);
    CHECK(f.roots[0].children[0].children[0].proc.pid == 11);
    CHECK(f.process_count == 3);
    CHECK_FALSE(f.truncated);
}

TEST_CASE("组树：孤儿升格为根") {
    const std::vector<ProcessRecord> rows{rec(5, 999, "orphan"), rec(6, 5, "kid")};
    Query q;
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.roots.size() == 1);
    CHECK(f.roots[0].proc.pid == 5);
    REQUIRE(f.roots[0].children.size() == 1);
    CHECK(f.roots[0].children[0].proc.pid == 6);
}

TEST_CASE("组树：pid==ppid 当根且不无限递归") {
    const std::vector<ProcessRecord> rows{rec(0, 0, "Idle"), rec(4, 0, "System")};
    Query q;
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.roots.size() == 1);
    CHECK(f.roots[0].proc.pid == 0);
    REQUIRE(f.roots[0].children.size() == 1);
    CHECK(f.roots[0].children[0].proc.pid == 4);
}

TEST_CASE("组树：环 A↔B 深度有限") {
    const std::vector<ProcessRecord> rows{rec(8, 9, "a"), rec(9, 8, "b")};
    Query q;
    const ForestResult f = build_forest(rows, q, true);
    CHECK(f.found);
    CHECK(f.process_count == 2);
    CHECK_FALSE(f.roots.empty());
    CHECK_FALSE(f.warnings.empty());
}

TEST_CASE("组树：depth 0 截孩子") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "root"), rec(2, 1, "child")};
    Query q;
    q.depth = 0;
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.roots.size() == 1);
    CHECK(f.roots[0].children.empty());
    CHECK(f.truncated);
    CHECK(f.process_count == 1);
}

TEST_CASE("组树：按 pid 过滤子树") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "a"), rec(2, 1, "b"), rec(3, 2, "c")};
    Query q;
    q.kind = QueryKind::Pid;
    q.pid = 2;
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.found);
    REQUIRE(f.roots.size() == 1);
    CHECK(f.roots[0].proc.pid == 2);
    REQUIRE(f.roots[0].children.size() == 1);
    CHECK(f.roots[0].children[0].proc.pid == 3);
}

TEST_CASE("组树：按 pid 未找到") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "a")};
    Query q;
    q.kind = QueryKind::Pid;
    q.pid = 99;
    const ForestResult f = build_forest(rows, q, true);
    CHECK_FALSE(f.found);
}

TEST_CASE("组树：按名多个匹配各成根") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "svc.exe"), rec(2, 1, "worker.exe"), rec(3, 1, "worker.exe")};
    Query q;
    q.kind = QueryKind::Name;
    q.name = std::string("worker");
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.found);
    REQUIRE(f.roots.size() == 2);
    CHECK(f.roots[0].proc.pid == 2);
    CHECK(f.roots[1].proc.pid == 3);
}
