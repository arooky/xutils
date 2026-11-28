#include "core/dot.hpp"
#include "core/tree.hpp"
#include "output/envelope.hpp"

#include <doctest/doctest.h>
#include <sstream>

using proctree::core::OutputFormat;
using proctree::core::ParseFormatResult;
using proctree::core::ProcessRecord;
using proctree::core::ShowColumn;
using proctree::core::TreeNode;
using proctree::core::format_dot;
using proctree::core::parse_format;

namespace {

ProcessRecord rec(std::uint32_t pid, std::uint32_t ppid, std::string name) {
    ProcessRecord r;
    r.pid = pid;
    r.ppid = ppid;
    r.name = std::move(name);
    return r;
}

TreeNode node(std::uint32_t pid, std::uint32_t ppid, std::string name) {
    TreeNode n;
    n.proc = rec(pid, ppid, std::move(name));
    return n;
}

}  // namespace

TEST_CASE("人类树前缀在深层返回后保持兄弟顺序与连接线") {
    proctree::output::QueryResult report;
    auto root = node(1, 0, "root");
    auto branch = node(2, 1, "branch");
    branch.children.push_back(node(3, 2, "leaf-a"));
    branch.children.push_back(node(4, 2, "leaf-b"));
    root.children.push_back(std::move(branch));
    root.children.push_back(node(5, 1, "last"));
    report.roots.push_back(std::move(root));
    proctree::output::RenderOptions render;
    render.no_color = true;
    std::ostringstream out, err;
    proctree::output::write_query(out, err, report, render);
    CHECK(out.str() == "root [1]\n├── branch [2]\n│   ├── leaf-a [3]\n│   └── leaf-b [4]\n└── last [5]\n");
    CHECK(err.str().empty());
}

TEST_CASE("parse_format 仅允许 dot") {
    const ParseFormatResult ok = parse_format("dot");
    REQUIRE(ok.ok);
    CHECK(ok.format == OutputFormat::Dot);

    const ParseFormatResult padded = parse_format("  dot  ");
    REQUIRE(padded.ok);
    CHECK(padded.format == OutputFormat::Dot);
}

TEST_CASE("parse_format 空与未知失败") {
    CHECK_FALSE(parse_format("").ok);
    CHECK_FALSE(parse_format("  ").ok);
    CHECK_FALSE(parse_format("tree").ok);
    CHECK_FALSE(parse_format("json").ok);
    CHECK_FALSE(parse_format("DOT").ok);
    const ParseFormatResult mermaid = parse_format("mermaid");
    CHECK_FALSE(mermaid.ok);
    CHECK(mermaid.error.find("mermaid") != std::string::npos);
}

TEST_CASE("format_dot 父子边与节点 pid/name") {
    TreeNode a = node(1, 0, "init");
    TreeNode b = node(10, 1, "parent");
    TreeNode c = node(11, 10, "child");
    b.children.push_back(std::move(c));
    a.children.push_back(std::move(b));
    const std::string dot = format_dot({a}, {}, true, false);
    CHECK(dot.find("digraph {") != std::string::npos);
    CHECK(dot.find("1 [label=\"init\"];") != std::string::npos);
    CHECK(dot.find("10 [label=\"parent\"];") != std::string::npos);
    CHECK(dot.find("11 [label=\"child\"];") != std::string::npos);
    CHECK(dot.find("1 -> 10;") != std::string::npos);
    CHECK(dot.find("10 -> 11;") != std::string::npos);
    CHECK(dot.find("0 -> 1;") == std::string::npos);
}

TEST_CASE("format_dot 转义引号与反斜杠") {
    TreeNode n = node(3, 0, "a\"b\\c");
    const std::string dot = format_dot({n}, {}, true, false);
    CHECK(dot.find("3 [label=\"a\\\"b\\\\c\"];") != std::string::npos);
}

TEST_CASE("format_dot --show 进入 label") {
    TreeNode n = node(4, 0, "app");
    n.proc.exe_path = "C:\\app.exe";
    n.proc.memory = 1024;
    n.proc.user = "DOMAIN\\me";
    const std::string dot =
        format_dot({n}, {ShowColumn::Path, ShowColumn::Memory, ShowColumn::User}, true, false);
    CHECK(dot.find("4 [label=\"app\\nC:\\\\app.exe\\n1024\\nDOMAIN\\\\me\"];") != std::string::npos);
}

TEST_CASE("format_dot 孤儿根不画到缺失父进程的边") {
    TreeNode orphan = node(5, 999, "orphan");
    TreeNode kid = node(6, 5, "kid");
    orphan.children.push_back(std::move(kid));
    const std::string dot = format_dot({orphan}, {}, true, false);
    CHECK(dot.find("5 [label=\"orphan\"];") != std::string::npos);
    CHECK(dot.find("6 [label=\"kid\"];") != std::string::npos);
    CHECK(dot.find("5 -> 6;") != std::string::npos);
    CHECK(dot.find("999 -> 5;") == std::string::npos);
}

TEST_CASE("format_dot 多根仍是一个 digraph") {
    const std::string dot = format_dot({node(1, 0, "a"), node(2, 0, "b")}, {}, true, false);
    const auto first = dot.find("digraph {");
    const auto second = dot.find("digraph {", first == std::string::npos ? 0 : first + 1);
    CHECK(first != std::string::npos);
    CHECK(second == std::string::npos);
    CHECK(dot.find("1 [label=\"a\"];") != std::string::npos);
    CHECK(dot.find("2 [label=\"b\"];") != std::string::npos);
}
