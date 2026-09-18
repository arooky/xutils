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

bool forest_has_pid(const proctree::core::TreeNode& n, std::uint32_t pid) {
    if (n.proc.pid == pid) {
        return true;
    }
    for (const auto& c : n.children) {
        if (forest_has_pid(c, pid)) {
            return true;
        }
    }
    return false;
}

TEST_CASE("ancestors：从 C 走到 A，旁系 D 不出现，后代 E 保留") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "A"), rec(10, 1, "B"), rec(11, 10, "C"), rec(12, 10, "D"),
                                         rec(13, 11, "E")};
    Query q;
    q.kind = QueryKind::Pid;
    q.pid = 11;
    q.ancestors = true;
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.found);
    REQUIRE(f.roots.size() == 1);
    CHECK(f.roots[0].proc.pid == 1);
    REQUIRE(f.roots[0].children.size() == 1);
    CHECK(f.roots[0].children[0].proc.pid == 10);
    REQUIRE(f.roots[0].children[0].children.size() == 1);
    CHECK(f.roots[0].children[0].children[0].proc.pid == 11);
    REQUIRE(f.roots[0].children[0].children[0].children.size() == 1);
    CHECK(f.roots[0].children[0].children[0].children[0].proc.pid == 13);
    CHECK_FALSE(forest_has_pid(f.roots[0], 12));
    CHECK(f.process_count == 4);
    CHECK_FALSE(f.truncated);
}

TEST_CASE("ancestors：目标已是森林根则与单独 --pid 相同") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "A"), rec(2, 1, "B")};
    Query q;
    q.kind = QueryKind::Pid;
    q.pid = 1;
    q.ancestors = true;
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.roots.size() == 1);
    CHECK(f.roots[0].proc.pid == 1);
    REQUIRE(f.roots[0].children.size() == 1);
    CHECK(f.roots[0].children[0].proc.pid == 2);
}

TEST_CASE("ancestors：pid 未找到") {
    Query q;
    q.kind = QueryKind::Pid;
    q.pid = 99;
    q.ancestors = true;
    const ForestResult f = build_forest({rec(1, 0, "A")}, q, true);
    CHECK_FALSE(f.found);
}

TEST_CASE("ancestors：depth 0 截在森林根") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "A"), rec(10, 1, "B"), rec(11, 10, "C")};
    Query q;
    q.kind = QueryKind::Pid;
    q.pid = 11;
    q.ancestors = true;
    q.depth = 0;
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.roots.size() == 1);
    CHECK(f.roots[0].proc.pid == 1);
    CHECK(f.roots[0].children.empty());
    CHECK(f.truncated);
    CHECK(f.process_count == 1);
}

TEST_CASE("ancestors：按名两匹配按目标 pid 排序且各走一条链") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "svc.exe"), rec(2, 1, "worker.exe"), rec(3, 1, "worker.exe")};
    Query q;
    q.kind = QueryKind::Name;
    q.name = std::string("worker");
    q.ancestors = true;
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.roots.size() == 2);
    CHECK(f.roots[0].proc.pid == 1);
    CHECK(f.roots[1].proc.pid == 1);
    CHECK(forest_has_pid(f.roots[0], 2));
    CHECK_FALSE(forest_has_pid(f.roots[0], 3));
    CHECK(forest_has_pid(f.roots[1], 3));
    CHECK_FALSE(forest_has_pid(f.roots[1], 2));
}

TEST_CASE("ancestors：Linux comm 精确匹配同样走链") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "init"), rec(20, 1, "bash"), rec(21, 20, "sleep")};
    Query q;
    q.kind = QueryKind::Name;
    q.name = std::string("sleep");
    q.ancestors = true;
    const ForestResult f = build_forest(rows, q, false);
    REQUIRE(f.roots.size() == 1);
    CHECK(f.roots[0].proc.pid == 1);
    CHECK(forest_has_pid(f.roots[0], 20));
    CHECK(forest_has_pid(f.roots[0], 21));
}

TEST_CASE("ancestors：向上遇环深度有限") {
    const std::vector<ProcessRecord> rows{rec(8, 9, "a"), rec(9, 8, "b")};
    Query q;
    q.kind = QueryKind::Pid;
    q.pid = 8;
    q.ancestors = true;
    const ForestResult f = build_forest(rows, q, true);
    CHECK(f.found);
    CHECK(f.process_count >= 1);
    CHECK_FALSE(f.roots.empty());
    CHECK_FALSE(f.warnings.empty());
    CHECK(forest_has_pid(f.roots[0], 8));
}
