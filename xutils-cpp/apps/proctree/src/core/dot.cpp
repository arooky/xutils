#include "dot.hpp"

#include <ostream>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

namespace proctree::core {
namespace {

std::string_view trim(std::string_view s) {
    while (!s.empty() && (s.front() == ' ' || s.front() == '\t')) {
        s.remove_prefix(1);
    }
    while (!s.empty() && (s.back() == ' ' || s.back() == '\t')) {
        s.remove_suffix(1);
    }
    return s;
}

std::string escape_dot_label(std::string_view s) {
    std::string out;
    out.reserve(s.size());
    for (char c : s) {
        switch (c) {
            case '\\':
                out += "\\\\";
                break;
            case '"':
                out += "\\\"";
                break;
            case '\n':
                out += "\\n";
                break;
            case '\r':
                break;
            default:
                out.push_back(c);
                break;
        }
    }
    return out;
}

std::vector<std::string> label_parts(const TreeNode& n, bool windows, const std::vector<ShowColumn>& cols,
                                     bool verbose) {
    std::vector<std::string> parts;
    parts.push_back(n.proc.name);

    bool has_path = false;
    for (auto c : cols) {
        if (c == ShowColumn::Path) {
            has_path = true;
            break;
        }
    }
    const auto& path = windows ? n.proc.exe_path : n.proc.exe;
    if (verbose && !has_path && path && !path->empty()) {
        parts.push_back(*path);
    }
    for (auto c : cols) {
        switch (c) {
            case ShowColumn::Path:
                if (path && !path->empty()) {
                    parts.push_back(*path);
                }
                break;
            case ShowColumn::Memory:
                if (n.proc.memory) {
                    parts.push_back(std::to_string(*n.proc.memory));
                }
                break;
            case ShowColumn::User:
                if (n.proc.user && !n.proc.user->empty()) {
                    parts.push_back(*n.proc.user);
                }
                break;
        }
    }
    return parts;
}

std::string node_label(const TreeNode& n, bool windows, const std::vector<ShowColumn>& cols, bool verbose) {
    const auto parts = label_parts(n, windows, cols, verbose);
    std::string joined;
    for (std::size_t i = 0; i < parts.size(); ++i) {
        if (i > 0) {
            joined += '\n';
        }
        joined += parts[i];
    }
    return escape_dot_label(joined);
}

void emit_nodes(std::ostream& out, const TreeNode& n, bool windows, const std::vector<ShowColumn>& cols,
                bool verbose) {
    std::vector<const TreeNode*> pending{&n};
    while (!pending.empty() && out) {
        const auto* node = pending.back();
        pending.pop_back();
        out << "  " << node->proc.pid << " [label=\"" << node_label(*node, windows, cols, verbose) << "\"];\n";
        for (auto child = node->children.rbegin(); child != node->children.rend(); ++child) {
            pending.push_back(&*child);
        }
    }
}

void emit_edges(std::ostream& out, const TreeNode& n) {
    struct Frame { const TreeNode* node; std::size_t next = 0; };
    std::vector<Frame> stack{{&n}};
    while (!stack.empty() && out) {
        auto& frame = stack.back();
        if (frame.next == frame.node->children.size()) {
            stack.pop_back();
            continue;
        }
        const auto& child = frame.node->children[frame.next++];
        out << "  " << frame.node->proc.pid << " -> " << child.proc.pid << ";\n";
        stack.push_back({&child});
    }
}

}  // namespace

ParseFormatResult parse_format(std::string_view spec) {
    ParseFormatResult r;
    const auto token = trim(spec);
    if (token.empty()) {
        r.error = "--format 不能为空";
        return r;
    }
    if (token == "dot") {
        r.ok = true;
        r.format = OutputFormat::Dot;
        return r;
    }
    r.error = "未知 --format：" + std::string(token);
    return r;
}

std::string format_dot(const std::vector<TreeNode>& roots, const std::vector<ShowColumn>& show, bool windows,
                       bool verbose) {
    std::ostringstream out;
    out << "digraph {\n";
    for (const auto& root : roots) {
        emit_nodes(out, root, windows, show, verbose);
    }
    for (const auto& root : roots) {
        emit_edges(out, root);
    }
    out << "}\n";
    return out.str();
}

}  // namespace proctree::core
