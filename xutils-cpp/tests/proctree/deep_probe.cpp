// 独立进程中的深链回归；不创建系统进程，不读取真实进程表。
#include "core/tree.hpp"
#include "core/dot.hpp"
#include "output/envelope.hpp"

#include <iostream>
#include <string>
#include <vector>

struct Discard : std::streambuf {
    std::uint64_t bytes = 0;
    std::streamsize xsputn(const char*, std::streamsize count) override {
        bytes += static_cast<std::uint64_t>(count);
        return count;
    }
    int_type overflow(int_type c) override {
        if (!traits_type::eq_int_type(c, traits_type::eof())) ++bytes;
        return traits_type::not_eof(c);
    }
};

int main(int argc, char** argv) {
    const bool limited = argc == 1 || std::string(argv[1]) == "limited";
    const std::string mode = argc > 1 ? argv[1] : "limited";
    std::vector<proctree::core::ProcessRecord> rows;
    // 漂亮打印的缩进本身是二次方输出量，较小样本验证该格式，非产品深度限制。
    const std::uint32_t count = mode == "pretty" ? 2000 : 20000;
    rows.reserve(count);
    for (std::uint32_t pid = 1; pid <= count; ++pid) {
        proctree::core::ProcessRecord row;
        row.pid = pid;
        row.ppid = mode == "mixed" && pid > count / 2 ? count / 2 : pid - 1;
        row.name = "process";
        rows.push_back(std::move(row));
    }
    proctree::core::Query query;
    if (limited) query.depth = 0;
    if (mode == "ancestors") {
        query.kind = proctree::core::QueryKind::Pid;
        query.pid = count;
        query.ancestors = true;
    }
    if (mode == "duplicate") {
        rows[count / 2 - 1].name = "match";
        rows[count * 3 / 4 - 1].name = "match";
        query.kind = proctree::core::QueryKind::Name;
        query.name = "match";
    }
    const auto expected = limited ? 1 : mode == "duplicate" ? count * 3 / 4 + 2 : count;
    {
        auto result = proctree::core::build_forest(rows, query, false);
        if (result.roots.size() != (mode == "duplicate" ? 2u : 1u) ||
            result.process_count != static_cast<int>(expected)) return 1;
        if (result.truncated != limited) return 2;
        if (!limited) {
            auto copy = result;
            // 覆盖已有深树被复制赋值、移动赋值替换及自赋值时的释放路径。
            copy.roots = result.roots;
            auto replacement = result.roots;
            replacement = std::move(copy.roots);
            replacement.front() = result.roots.front();
            replacement.front() = replacement.front();
            std::vector<const proctree::core::TreeNode*> pending;
            for (const auto& root : replacement) pending.push_back(&root);
            std::uint32_t visited = 0;
            while (!pending.empty()) {
                const auto* node = pending.back();
                pending.pop_back();
                if (++visited > expected || node->proc.pid == 0 || node->proc.pid > count) return 3;
                const auto& row = rows[node->proc.pid - 1];
                if (node->proc.ppid != row.ppid || node->proc.name != row.name) return 4;
                for (const auto& child : node->children) pending.push_back(&child);
            }
            if (visited != expected) return 5;
        }
        if (mode == "json" || mode == "pretty" || mode == "quiet" || mode == "dot" || mode == "human" || mode == "mixed") {
            proctree::output::QueryResult report;
            report.roots = std::move(result.roots);
            report.process_count = result.process_count;
            report.platform = "linux";
            Discard sink;
            std::ostream out(&sink);
            if (mode == "dot") {
                out << proctree::core::format_dot(report.roots, {}, false, false);
            } else {
                proctree::output::RenderOptions render;
                render.json = mode == "json" || mode == "pretty";
                render.jsonl = mode != "pretty";
                render.quiet = mode == "quiet";
                render.no_color = true;
                proctree::output::write_query(out, std::cerr, report, render);
            }
            if (sink.bytes < count || !out) return 6;
        }
    }
    std::cout << mode << ": " << count << " nodes built and destroyed\n";
}
