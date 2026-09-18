#include "tree.hpp"

#include <algorithm>
#include <functional>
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
    int s = 1;
    for (const auto& c : n.children) {
        s += count_nodes(c);
    }
    return s;
}

void apply_depth(TreeNode& n, int remaining, bool& truncated) {
    if (remaining <= 0) {
        if (!n.children.empty()) {
            truncated = true;
        }
        n.children.clear();
        return;
    }
    for (auto& c : n.children) {
        apply_depth(c, remaining - 1, truncated);
    }
}

// 从目标沿 ppid 走到森林根；chain 自近到远为 parent、grandparent、…、root（不含目标）。
TreeNode wrap_ancestors(TreeNode target_tree,
                        const std::unordered_map<std::uint32_t, const ProcessRecord*>& by_pid,
                        const std::unordered_set<std::uint32_t>& pids, std::vector<std::string>& warnings) {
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
        if (r.ppid == r.pid || pids.count(r.ppid) == 0) {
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
    std::unordered_set<std::uint32_t> pids;
    pids.reserve(records.size());
    for (const auto& r : records) {
        by_pid[r.pid] = &r;
        pids.insert(r.pid);
    }

    std::unordered_map<std::uint32_t, std::vector<std::uint32_t>> children;
    std::vector<std::uint32_t> natural_roots;
    for (const auto& r : records) {
        if (r.ppid != r.pid && pids.count(r.ppid) != 0) {
            children[r.ppid].push_back(r.pid);
        } else {
            natural_roots.push_back(r.pid);
        }
    }
    for (auto& [_, kids] : children) {
        std::sort(kids.begin(), kids.end());
        kids.erase(std::unique(kids.begin(), kids.end()), kids.end());
    }

    std::unordered_set<std::uint32_t> placed;

    std::function<std::optional<TreeNode>(std::uint32_t, std::unordered_set<std::uint32_t>&)> walk;
    walk = [&](std::uint32_t pid, std::unordered_set<std::uint32_t>& ancestors) -> std::optional<TreeNode> {
        const auto it = by_pid.find(pid);
        if (it == by_pid.end()) {
            return std::nullopt;
        }
        if (ancestors.count(pid) != 0) {
            out.warnings.push_back("检测到进程环，已将 pid=" + std::to_string(pid) + " 升格为根");
            return std::nullopt;
        }
        TreeNode node;
        node.proc = *it->second;
        ancestors.insert(pid);
        placed.insert(pid);
        const auto cit = children.find(pid);
        if (cit != children.end()) {
            for (std::uint32_t c : cit->second) {
                if (ancestors.count(c) != 0) {
                    out.warnings.push_back("检测到进程环，已将 pid=" + std::to_string(c) + " 升格为根");
                    continue;
                }
                auto child = walk(c, ancestors);
                if (child) {
                    node.children.push_back(std::move(*child));
                }
            }
        }
        ancestors.erase(pid);
        return node;
    };

    auto collect_from = [&](std::vector<std::uint32_t> roots) {
        std::sort(roots.begin(), roots.end());
        roots.erase(std::unique(roots.begin(), roots.end()), roots.end());
        for (std::uint32_t r : roots) {
            if (placed.count(r) != 0 && query.kind == QueryKind::All) {
                continue;
            }
            std::unordered_set<std::uint32_t> ancestors;
            auto n = walk(r, ancestors);
            if (n) {
                out.roots.push_back(std::move(*n));
            }
        }
    };

    if (query.kind == QueryKind::Pid) {
        if (!query.pid || by_pid.count(*query.pid) == 0) {
            out.found = false;
            return out;
        }
        collect_from({*query.pid});
        if (query.ancestors && !out.roots.empty()) {
            out.roots[0] = wrap_ancestors(std::move(out.roots[0]), by_pid, pids, out.warnings);
        }
    } else if (query.kind == QueryKind::Name) {
        std::vector<std::uint32_t> matches;
        const std::string_view q = query.name ? std::string_view(*query.name) : std::string_view{};
        for (const auto& r : records) {
            if (name_matches(r.name, q, windows_names)) {
                matches.push_back(r.pid);
            }
        }
        std::sort(matches.begin(), matches.end());
        matches.erase(std::unique(matches.begin(), matches.end()), matches.end());
        out.match_count = static_cast<int>(matches.size());
        if (matches.empty()) {
            out.found = false;
            return out;
        }
        // 每个匹配各自成根：允许同一节点出现在另一匹配子树中，故不跳过已 placed
        placed.clear();
        for (std::uint32_t r : matches) {
            std::unordered_set<std::uint32_t> ancestors;
            auto n = walk(r, ancestors);
            if (n) {
                out.roots.push_back(std::move(*n));
            }
        }
        std::sort(out.roots.begin(), out.roots.end(),
                  [](const TreeNode& a, const TreeNode& b) { return a.proc.pid < b.proc.pid; });
        if (query.ancestors) {
            for (auto& root : out.roots) {
                root = wrap_ancestors(std::move(root), by_pid, pids, out.warnings);
            }
        }
    } else {
        collect_from(natural_roots);
        std::vector<std::uint32_t> leftover;
        for (const auto& r : records) {
            if (placed.count(r.pid) == 0) {
                leftover.push_back(r.pid);
            }
        }
        if (!leftover.empty()) {
            for (std::uint32_t p : leftover) {
                if (placed.count(p) == 0) {
                    out.warnings.push_back("检测到进程环，已将 pid=" + std::to_string(p) + " 升格为根");
                }
            }
            collect_from(leftover);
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
