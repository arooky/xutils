#include "core/tree.hpp"

#include <doctest/doctest.h>

using proctree::core::ForestResult;
using proctree::core::ProcessRecord;
using proctree::core::TreeNode;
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

TEST_CASE("组树：小 PID 挂在环下，只将真正的环根升格") {
    const std::vector<ProcessRecord> rows{rec(1, 2, "svc"), rec(2, 3, "svc"), rec(3, 2, "third")};
    Query q;
    const auto f = build_forest(rows, q, false);
    CHECK(f.process_count == 3);
    REQUIRE(f.roots.size() == 1);
    REQUIRE(f.warnings.size() == 1);
    CHECK(f.warnings[0] == "检测到进程环，已将 pid=2 升格为根");
    const auto& root = f.roots.front();
    CHECK(root.proc.pid == 2);
    CHECK(root.proc.ppid == 3);
    REQUIRE(root.children.size() == 2);
    CHECK(root.children[0].proc.pid == 1);
    CHECK(root.children[1].proc.pid == 3);
    CHECK(root.children[1].children.empty());

    q.depth = 0;
    const auto limited = build_forest(rows, q, false);
    CHECK(limited.truncated);
    CHECK(limited.process_count == 1);
    CHECK(limited.warnings == f.warnings);
    REQUIRE(limited.roots.size() == 1);
    CHECK(limited.roots[0].proc.pid == 2);

    q = {};
    q.kind = QueryKind::Name;
    q.name = "svc";
    const auto named = build_forest(rows, q, false);
    CHECK(named.match_count == 2);
    CHECK(named.process_count == 4);
    REQUIRE(named.roots.size() == 2);
    CHECK(named.roots[0].proc.pid == 1);
    REQUIRE(named.roots[1].children.size() == 2);
    CHECK(named.roots[1].children[0].proc.pid == 1);
}

TEST_CASE("组树：多环、普通根和重复 PID 更新父边，环入口不一定最小") {
    const std::vector<ProcessRecord> rows{
        rec(1, 7, "old"), rec(9, 8, "a"), rec(7, 7, "root"), rec(8, 9, "b"),
        rec(2, 9, "leaf"), rec(4, 5, "c"), rec(5, 4, "d"), rec(1, 5, "new")};
    const auto f = build_forest(rows, {}, false);
    CHECK(f.process_count == 7);
    REQUIRE(f.roots.size() == 3);
    CHECK(f.roots[0].proc.pid == 4);
    CHECK(f.roots[1].proc.pid == 7);
    CHECK(f.roots[1].children.empty());
    CHECK(f.roots[2].proc.pid == 8);
    REQUIRE(f.roots[0].children.size() == 1);
    REQUIRE(f.roots[0].children.front().children.size() == 1);
    CHECK(f.roots[0].children.front().children.front().proc.name == "new");
    REQUIRE(f.warnings.size() == 2);
    CHECK(f.warnings[0] == "检测到进程环，已将 pid=4 升格为根");
    CHECK(f.warnings[1] == "检测到进程环，已将 pid=8 升格为根");
}

TEST_CASE("组树：大环挂长链，每个 PID 唯一且每条父边保真") {
    for (const auto size : {1000u, 10000u, 50000u}) {
        CAPTURE(size);
        const auto first = size / 2 + 1;
        std::vector<ProcessRecord> rows;
        rows.reserve(size);
        for (std::uint32_t pid = 1; pid <= size; ++pid) {
            rows.push_back(rec(pid, pid == size ? first : pid + 1, "test"));
        }
        const auto f = build_forest(rows, {}, false);
        REQUIRE(f.roots.size() == 1);
        CHECK(f.roots.front().proc.pid == first);
        REQUIRE(f.warnings.size() == 1);
        CHECK(f.warnings.front() == "检测到进程环，已将 pid=" + std::to_string(first) + " 升格为根");
        CHECK(f.process_count == static_cast<int>(size));
        std::vector<bool> seen(size + 1);
        std::vector<const TreeNode*> pending{&f.roots.front()};
        std::uint32_t visited = 0;
        while (!pending.empty()) {
            const auto* node = pending.back();
            pending.pop_back();
            const auto pid = node->proc.pid;
            REQUIRE(pid >= 1);
            REQUIRE(pid <= size);
            REQUIRE_FALSE(seen[pid]);
            seen[pid] = true;
            ++visited;
            CHECK(node->proc.ppid == rows[pid - 1].ppid);
            for (const auto& child : node->children) {
                CHECK(child.proc.ppid == pid);
                pending.push_back(&child);
            }
        }
        CHECK(visited == size);
    }
}

TEST_CASE("组树：depth 0 截孩子") {
    const std::vector<ProcessRecord> rows{rec(1, 0, "root"), rec(2, 1, "child")};
    Query q;
    q.depth = 0;
    const ForestResult f = build_forest(rows, q, true);
    REQUIRE(f.roots.size() == 1);
    CHECK(f.roots[0].children.empty());
    CHECK(f.truncated);
    CHECK_FALSE(f.target_truncated);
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

bool forest_has_pid(const TreeNode& n, std::uint32_t pid) {
    std::vector<const TreeNode*> pending{&n};
    while (!pending.empty()) {
        const auto* node = pending.back();
        pending.pop_back();
        if (node->proc.pid == pid) return true;
        for (const auto& child : node->children) pending.push_back(&child);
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
    CHECK(f.target_truncated);
    CHECK(f.process_count == 1);
    q.depth = 1;
    CHECK(build_forest(rows, q, true).target_truncated);
    q.depth = 2;
    CHECK_FALSE(build_forest(rows, q, true).target_truncated);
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

TEST_CASE("组树：截断环回边不算隐藏孩子，隐藏了普通后代才算") {
    std::vector<ProcessRecord> rows{rec(8, 9, "svc"), rec(9, 8, "other")};
    Query q;
    q.depth = 1;
    for (const auto kind : {QueryKind::All, QueryKind::Pid, QueryKind::Name}) {
        q.kind = kind;
        q.pid = 8;
        q.name = "svc";
        const auto whole = build_forest(rows, q, false);
        CHECK_FALSE(whole.truncated);
        CHECK(whole.process_count == 2);
        REQUIRE(whole.warnings.size() == 1);
        rows.push_back(rec(1, 9, "leaf"));
        const auto limited = build_forest(rows, q, false);
        CHECK(limited.truncated);
        CHECK(limited.process_count == 2);
        CHECK(limited.warnings == whole.warnings);
        rows.pop_back();
    }
}

TEST_CASE("组树：祖先深度按最终根计算，裁掉目标仍保留匹配和环告警") {
    const std::vector<ProcessRecord> rows{rec(9, 8, "a"), rec(8, 9, "b"),
                                          rec(2, 8, "svc"), rec(3, 2, "svc")};
    Query q;
    q.kind = QueryKind::Name;
    q.name = "svc";
    q.ancestors = true;
    const auto full = build_forest(rows, q, false);
    REQUIRE(full.warnings.size() == 2);
    q.depth = 1;
    const auto shown = build_forest(rows, q, false);
    CHECK(shown.truncated);
    CHECK(shown.match_count == 2);
    CHECK(shown.process_count == 4);
    CHECK(shown.warnings == full.warnings);
    REQUIRE(shown.roots.size() == 2);
    for (const auto& root : shown.roots) {
        CHECK(root.proc.pid == 9);
        REQUIRE(root.children.size() == 1);
        CHECK(root.children.front().proc.pid == 8);
        CHECK(root.children.front().children.empty());
    }
}

TEST_CASE("组树：大量同名节点按各自深度展示，最后一项没有孩子") {
    constexpr std::uint32_t n = 3500;
    std::vector<ProcessRecord> rows;
    for (std::uint32_t i = 1; i <= n; ++i) rows.push_back(rec(i, i - 1, "svc"));
    Query q;
    q.kind = QueryKind::Name;
    q.name = "svc";
    q.depth = 1;
    const auto f = build_forest(rows, q, false);
    CHECK(f.match_count == static_cast<int>(n));
    CHECK(f.process_count == static_cast<int>(2 * n - 1));
    CHECK(f.truncated);
    REQUIRE(f.roots.size() == n);
    REQUIRE(f.roots.front().children.size() == 1);
    CHECK(f.roots.front().children.front().children.empty());
    CHECK(f.roots.back().children.empty());
}
