#include "tree.hpp"

#include <algorithm>
#include <string>
#include <unordered_map>
#include <unordered_set>

namespace proctree::core {
namespace {

std::string ascii_lower(std::string_view s) {
    std::string o(s);
    for (char& c : o) {
        if (c >= 'A' && c <= 'Z') {
            c = static_cast<char>(c - 'A' + 'a');
        }
    }
    return o;
}

std::string_view strip_exe_suffix(std::string_view s) {
    if (s.size() >= 4) {
        const auto tail = s.substr(s.size() - 4);
        if (ascii_lower(tail) == ".exe") {
            return s.substr(0, s.size() - 4);
        }
    }
    return s;
}

int count_nodes(const TreeNode& n) {
    int s = 0;
    std::vector<const TreeNode*> pending{&n};
    while (!pending.empty()) {
        const auto* node = pending.back();
        pending.pop_back();
        ++s;
        for (const auto& child : node->children) pending.push_back(&child);
    }
    return s;
}

void apply_depth(TreeNode& n, int remaining, bool& truncated) {
    std::vector<std::pair<TreeNode*, int>> pending{{&n, remaining}};
    while (!pending.empty()) {
        const auto [node, depth] = pending.back();
        pending.pop_back();
        if (depth <= 0) {
            if (!node->children.empty()) truncated = true;
            node->children.clear();
        } else {
            for (auto& child : node->children) pending.emplace_back(&child, depth - 1);
        }
    }
}

// 从目标沿 ppid 走到森林根；chain 自近到远为 parent、grandparent、…、root（不含目标）。
TreeNode wrap_ancestors(TreeNode target_tree,
                        const std::unordered_map<std::uint32_t, const ProcessRecord*>& by_pid,
                        std::vector<std::string>& warnings) {
    const std::uint32_t target = target_tree.proc.pid;
    std::vector<std::uint32_t> upward;
    std::unordered_set<std::uint32_t> seen;
    seen.insert(target);
    std::uint32_t cur = target;
    for (;;) {
        const auto it = by_pid.find(cur);
        if (it == by_pid.end()) {
            break;
        }
        const ProcessRecord& r = *it->second;
        if (r.ppid == r.pid || !by_pid.contains(r.ppid)) {
            break;
        }
        if (seen.count(r.ppid) != 0) {
            warnings.push_back("检测到进程环，已将 pid=" + std::to_string(r.ppid) + " 升格为根");
            break;
        }
        seen.insert(r.ppid);
        upward.push_back(r.ppid);
        cur = r.ppid;
    }
    TreeNode acc = std::move(target_tree);
    for (std::uint32_t pid : upward) {
        TreeNode parent;
        parent.proc = *by_pid.at(pid);
        parent.children.push_back(std::move(acc));
        acc = std::move(parent);
    }
    return acc;
}

}  // namespace

TreeNode::TreeNode(const TreeNode& other) : proc(other.proc) {
    std::vector<std::pair<const TreeNode*, TreeNode*>> pending{{&other, this}};
    while (!pending.empty()) {
        const auto [source, destination] = pending.back();
        pending.pop_back();
        destination->children.resize(source->children.size());
        for (std::size_t i = 0; i < source->children.size(); ++i) {
            destination->children[i].proc = source->children[i].proc;
            pending.emplace_back(&source->children[i], &destination->children[i]);
        }
    }
}

TreeNode& TreeNode::operator=(const TreeNode& other) {
    if (this != &other) {
        TreeNode copy(other);
        *this = std::move(copy);
    }
    return *this;
}

TreeNode::~TreeNode() {
    // 后序清空叶节点，避免 vector<TreeNode> 的默认递归析构。
    // 临时父指针使用节点自身空间，释放过程不再申请工作内存。
    TreeNode* node = this;
    for (;;) {
        if (!node->children.empty()) {
            auto* child = &node->children.back();
            child->destruction_parent_ = node;
            node = child;
        } else {
            if (node == this) break;
            auto* parent = node->destruction_parent_;
            parent->children.pop_back();
            node = parent;
        }
    }
}

bool name_matches(std::string_view process_name, std::string_view query, bool windows_names) {
    if (windows_names) {
        return ascii_lower(strip_exe_suffix(process_name)) == ascii_lower(strip_exe_suffix(query));
    }
    return process_name == query;
}

ForestResult build_forest(const std::vector<ProcessRecord>& records, const Query& query, bool windows_names) {
    ForestResult out;
    std::unordered_map<std::uint32_t, const ProcessRecord*> by_pid;
    by_pid.reserve(records.size());
    for (const auto& r : records) {
        by_pid[r.pid] = &r;
    }

    std::unordered_map<std::uint32_t, std::vector<std::uint32_t>> children;
    std::vector<std::uint32_t> natural_roots;
    // 用同一份 PID 索引决定节点与父边，避免重复记录挂到不同父节点。
    for (const auto& [pid, record] : by_pid) {
        if (record->ppid != pid && by_pid.contains(record->ppid)) {
            children[record->ppid].push_back(pid);
        } else {
            natural_roots.push_back(pid);
        }
    }
    for (auto& [_, kids] : children) {
        std::sort(kids.begin(), kids.end());
    }

    std::unordered_set<std::uint32_t> placed;
    const auto walk = [&](std::uint32_t pid) {
        auto& node = out.roots.emplace_back();
        node.proc = *by_pid.at(pid);
        if (query.kind == QueryKind::All) placed.insert(pid);
        struct Frame { TreeNode* node; std::size_t next = 0; };
        std::vector<Frame> stack{{&node}};
        while (!stack.empty()) {
            auto& frame = stack.back();
            const auto cit = children.find(frame.node->proc.pid);
            if (cit == children.end() || frame.next == cit->second.size()) {
                stack.pop_back();
                continue;
            }
            const auto c = cit->second[frame.next++];
            // 每个节点只有一个父节点，向下遍历遇到的回边只能指向本次起点。
            if (c == pid) {
                out.warnings.push_back("检测到进程环，已将 pid=" + std::to_string(c) + " 升格为根");
                continue;
            }
            auto& child = frame.node->children.emplace_back();
            child.proc = *by_pid.at(c);
            if (query.kind == QueryKind::All) placed.insert(c);
            stack.push_back({&child});
        }
    };

    if (query.kind == QueryKind::Pid) {
        if (!query.pid || by_pid.count(*query.pid) == 0) {
            out.found = false;
            return out;
        }
        walk(*query.pid);
        if (query.ancestors && !out.roots.empty()) {
            out.roots[0] = wrap_ancestors(std::move(out.roots[0]), by_pid, out.warnings);
        }
    } else if (query.kind == QueryKind::Name) {
        std::vector<std::uint32_t> matches;
        const std::string_view q = query.name ? std::string_view(*query.name) : std::string_view{};
        for (const auto& [pid, record] : by_pid) {
            if (name_matches(record->name, q, windows_names)) matches.push_back(pid);
        }
        std::sort(matches.begin(), matches.end());
        out.match_count = static_cast<int>(matches.size());
        if (matches.empty()) {
            out.found = false;
            return out;
        }
        // 每个匹配各自成根，允许在另一匹配的子树中重复出现。
        for (const auto pid : matches) walk(pid);
        if (query.ancestors) {
            for (auto& root : out.roots) {
                root = wrap_ancestors(std::move(root), by_pid, out.warnings);
            }
        }
    } else {
        placed.reserve(by_pid.size());
        for (const auto pid : natural_roots) walk(pid);

        // 未放置的分量没有自然根，但起点可能只是环的后代。沿唯一父链
        // 找到第一个重复节点，再选环内最小 PID，一次展开整个分量。
        std::vector<std::uint32_t> leftover;
        for (const auto& [pid, _] : by_pid) {
            if (!placed.contains(pid)) leftover.push_back(pid);
        }
        std::sort(leftover.begin(), leftover.end());
        const auto parent = [&](std::uint32_t pid) { return by_pid.at(pid)->ppid; };
        for (const auto pid : leftover) {
            if (placed.contains(pid)) continue;
            std::unordered_set<std::uint32_t> seen;
            auto entry = pid;
            while (seen.insert(entry).second) entry = parent(entry);
            auto root = entry;
            for (auto p = parent(entry); p != entry; p = parent(p)) {
                root = std::min(root, p);
            }
            walk(root);
        }
        std::sort(out.roots.begin(), out.roots.end(),
                  [](const TreeNode& a, const TreeNode& b) { return a.proc.pid < b.proc.pid; });
    }

    if (query.depth) {
        const int d = *query.depth;
        for (auto& root : out.roots) {
            apply_depth(root, d, out.truncated);
        }
    }

    for (const auto& root : out.roots) {
        out.process_count += count_nodes(root);
    }
    return out;
}

}  // namespace proctree::core
