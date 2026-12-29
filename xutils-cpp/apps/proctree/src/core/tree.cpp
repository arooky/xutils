#include "tree.hpp"

#include <algorithm>
#include <string>
#include <unordered_map>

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

// 全部父边留在索引中。展示树只在确实需要输出节点时才复制进程记录。
struct Link {
    const ProcessRecord* proc = nullptr;
    Link* parent = nullptr;
    std::vector<Link*> children;
    const Link* seen_from = nullptr;
    bool on_cycle = false;
};

bool pid_less(const Link* a, const Link* b) { return a->proc->pid < b->proc->pid; }

// 每个 PID 只有一条上行路径。即使 depth 遮住整个环，也要保留告警。
Link* find_cycle(Link* start) {
    if (start->seen_from) return nullptr;
    auto* entry = start;
    while (entry && !entry->seen_from) {
        entry->seen_from = start;
        entry = entry->parent;
    }
    if (!entry || entry->seen_from != start) return nullptr;

    auto* smallest = entry;
    auto* node = entry;
    do {
        node->on_cycle = true;
        if (pid_less(node, smallest)) smallest = node;
        node = node->parent;
    } while (node != entry);
    return smallest;
}

void warn_cycle(ForestResult& out, const Link* node) {
    out.warnings.push_back("检测到进程环，已将 pid=" + std::to_string(node->proc->pid) + " 升格为根");
}

void build_visible(ForestResult& out, const Link* target, const Query& query) {
    std::vector<const Link*> chain;
    if (query.ancestors) {
        const Link* entry = nullptr;
        for (auto* node = target; node; node = node->parent) {
            if (node == entry) {
                warn_cycle(out, node);
                break;
            }
            if (!entry && node->on_cycle) entry = node;
            chain.push_back(node);
        }
    }
    // 深度按最终的根计算。祖先链只展开通向目标的一条边。
    int remaining = std::max(0, query.depth.value_or(0));
    auto* root = &out.roots.emplace_back();
    while (chain.size() > 1) {
        root->proc = *chain.back()->proc;
        ++out.process_count;
        if (query.depth && remaining == 0) {
            out.truncated = true;
            out.target_truncated = true;
            return;
        }
        if (query.depth) --remaining;
        chain.pop_back();
        root = &root->children.emplace_back();
    }

    root->proc = *target->proc;
    ++out.process_count;
    struct Frame { const Link* link; TreeNode* node; std::size_t next = 0; };
    std::vector<Frame> stack{{target, root}};
    while (!stack.empty()) {
        auto& frame = stack.back();
        const auto& kids = frame.link->children;
        if (frame.next == kids.size()) {
            stack.pop_back();
            continue;
        }
        const auto* child = kids[frame.next++];
        if (child == target) continue;  // 环回边不算深度截断。
        if (query.depth && stack.size() - 1 >= static_cast<std::size_t>(remaining)) {
            out.truncated = true;
            stack.pop_back();
            continue;
        }
        auto& dest = frame.node->children.emplace_back();
        dest.proc = *child->proc;
        ++out.process_count;
        stack.push_back({child, &dest});
    }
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
    std::unordered_map<std::uint32_t, Link> index;
    index.reserve(records.size());
    for (const auto& r : records) index[r.pid].proc = &r;

    // 最后一条记录决定父边。按 PID 顺序连边，使同名根、兄弟和环分量的顺序稳定。
    std::vector<Link*> ordered;
    ordered.reserve(index.size());
    for (auto& [_, link] : index) ordered.push_back(&link);
    std::sort(ordered.begin(), ordered.end(), pid_less);

    std::vector<Link*> roots;
    const auto name = query.name ? std::string_view(*query.name) : std::string_view{};
    for (auto* node : ordered) {
        const auto& proc = *node->proc;
        const auto parent = index.find(proc.ppid);
        if (parent != index.end() && proc.ppid != proc.pid) {
            node->parent = &parent->second;
            node->parent->children.push_back(node);
        }
        if ((query.kind == QueryKind::All && !node->parent) ||
            (query.kind == QueryKind::Pid && proc.pid == query.pid) ||
            (query.kind == QueryKind::Name && name_matches(proc.name, name, windows_names))) {
            roots.push_back(node);
        }
    }
    if (query.kind == QueryKind::All) {
        for (auto* node : ordered) {
            if (auto* root = find_cycle(node)) {
                warn_cycle(out, root);
                roots.push_back(root);
            }
        }
        std::sort(roots.begin(), roots.end(), pid_less);
    } else {
        if (query.kind == QueryKind::Name) out.match_count = static_cast<int>(roots.size());
        out.found = !roots.empty();
        // 名称命中可重叠。先记录各目标子树的回边告警，再处理祖先链告警。
        for (auto* target : roots) {
            find_cycle(target);
            if (target->on_cycle) warn_cycle(out, target);
        }
    }
    out.roots.reserve(roots.size());
    for (const auto* target : roots) build_visible(out, target, query);
    return out;
}

}  // namespace proctree::core
