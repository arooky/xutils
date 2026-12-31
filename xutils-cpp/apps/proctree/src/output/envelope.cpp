#include "envelope.hpp"
#include "../../../../libs/display_field.hpp"

#include "version.hpp"

#include <nlohmann/json.hpp>

#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

#include <cstdlib>
#include <algorithm>
#include <type_traits>
#include <cstdint>
#include <string>
#include <string_view>

namespace proctree::output {
namespace {

nlohmann::json error_json(const ErrorInfo& e) {
    return nlohmann::json{{"code", e.code}, {"message", e.message}};
}

nlohmann::json envelope(bool ok, nlohmann::json result, const std::optional<ErrorInfo>& err) {
    nlohmann::json body;
    body["tool"] = proctree::kToolName;
    body["version"] = proctree::kToolVersion;
    body["command"] = "proctree";
    body["ok"] = ok;
    body["result"] = std::move(result);
    if (err) {
        body["error"] = error_json(*err);
    } else {
        body["error"] = nullptr;
    }
    return body;
}

void dump(std::ostream& out, const nlohmann::json& body, bool compact) {
    // 容器使用显式栈；标量转义和数字格式仍由 nlohmann::json 负责。
    // 保持原 dump(2)/dump(-1) 的空容器、排序及缩进，不生成整份输出字符串。
    using Json = nlohmann::json;
    struct Frame {
        const Json* value;
        Json::const_iterator next;
        std::size_t depth;
        bool first = true;
    };
    const auto scalar = [&](const Json& value) {
        out << value.dump(-1, ' ', false, Json::error_handler_t::replace);
    };
    const auto indent = [&](std::size_t depth) {
        static constexpr std::string_view spaces = "                                                                ";
        std::size_t remaining = depth * 2;
        while (remaining && out) {
            const auto count = std::min(remaining, spaces.size());
            out.write(spaces.data(), static_cast<std::streamsize>(count));
            remaining -= count;
        }
    };
    std::vector<Frame> stack;
    const Json* next = &body;
    std::size_t depth = 0;
    while (out) {
        if (next) {
            if (next->is_primitive() || next->empty()) {
                scalar(*next);
            } else {
                out << (next->is_object() ? '{' : '[');
                stack.push_back({next, next->cbegin(), depth});
            }
            next = nullptr;
        }
        if (stack.empty()) break;
        auto& frame = stack.back();
        if (frame.next == frame.value->cend()) {
            if (!compact) { out << '\n'; indent(frame.depth); }
            out << (frame.value->is_object() ? '}' : ']');
            stack.pop_back();
            continue;
        }
        if (!frame.first) out << ',';
        if (!compact) { out << '\n'; indent(frame.depth + 1); }
        frame.first = false;
        if (frame.value->is_object()) {
            scalar(Json(frame.next.key()));
            out << (compact ? ":" : ": ");
        }
        next = &frame.next.value();
        ++frame.next;
        depth = frame.depth + 1;
    }
    out << '\n';
}

bool stdout_tty() {
#ifdef _WIN32
    return _isatty(_fileno(stdout)) != 0;
#else
    return isatty(STDOUT_FILENO) != 0;
#endif
}

bool color_on(const RenderOptions& opts) {
    if (opts.no_color) {
        return false;
    }
    const char* nc = std::getenv("NO_COLOR");
    if (nc != nullptr && nc[0] != '\0') {
        return false;
    }
    return stdout_tty();
}

nlohmann::json opt_str(const std::optional<std::string>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json opt_int(const std::optional<int>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json opt_bool(const std::optional<bool>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json opt_u32(const std::optional<std::uint32_t>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

nlohmann::json opt_u64(const std::optional<std::uint64_t>& v) {
    return v ? nlohmann::json(*v) : nlohmann::json(nullptr);
}

template<class T>
const char* state_of(const std::optional<T>& value, bool applicable, bool requested) {
    if (!applicable) return "not_applicable";
    if (!requested) return "not_requested";
    if (!value) return "unavailable";
    if constexpr (std::is_same_v<T, std::string>) {
        if (value->empty()) return "empty";
    }
    return "available";
}

template<class Emit>
void field_status(const core::ProcessRecord& proc, const QueryResult& report, Emit emit) {
    const auto& fields = report.fields;
    const bool win = report.platform == "windows";
    emit("exe_path", state_of(proc.exe_path, win, fields.path));
    emit("session_id", state_of(proc.session_id, win, fields.machine_details));
    emit("wow64", state_of(proc.wow64, win, fields.machine_details));
    emit("uid", state_of(proc.uid, !win, fields.user));
    emit("cmdline", state_of(proc.cmdline, !win, fields.machine_details));
    emit("exe", state_of(proc.exe, !win, fields.path));
    emit("memory", state_of(proc.memory, true, fields.memory));
    emit("user", state_of(proc.user, true, fields.user));
}

void write_status(std::ostream& err, const QueryResult& report) {
    std::vector<const core::TreeNode*> pending;
    for (auto it = report.roots.rbegin(); it != report.roots.rend(); ++it) pending.push_back(&*it);
    while (!pending.empty() && err) {
        const auto* node = pending.back();
        pending.pop_back();
        err << "proctree: PID " << node->proc.pid;
        field_status(node->proc, report, [&](const char* key, const char* value) {
            err << " " << key << "=" << value;
        });
        err << '\n';
        for (auto it = node->children.rbegin(); it != node->children.rend(); ++it) pending.push_back(&*it);
    }
}

nlohmann::json node_fields(const core::TreeNode& n, const QueryResult& report) {
    nlohmann::json j;
    j["pid"] = n.proc.pid;
    j["ppid"] = n.proc.ppid;
    j["name"] = n.proc.name;
    if (!report.minimal) {
        j["exe_path"] = opt_str(n.proc.exe_path);
        j["session_id"] = opt_int(n.proc.session_id);
        j["thread_count"] = opt_int(n.proc.thread_count);
        j["wow64"] = opt_bool(n.proc.wow64);
        j["state"] = opt_str(n.proc.state);
        j["uid"] = opt_int(n.proc.uid);
        j["cmdline"] = opt_str(n.proc.cmdline);
        j["exe"] = opt_str(n.proc.exe);
    } else if (report.fields.path) {
        if (report.platform == "windows") j["exe_path"] = opt_str(n.proc.exe_path);
        else j["exe"] = opt_str(n.proc.exe);
    }
    if (!report.minimal || report.fields.memory) j["memory"] = opt_u64(n.proc.memory);
    if (!report.minimal || report.fields.user) j["user"] = opt_str(n.proc.user);
    if (report.diagnostics) {
        auto& status = j["field_status"];
        field_status(n.proc, report, [&](const char* key, const char* value) { status[key] = value; });
    }
    j["children"] = nlohmann::json::array();
    return j;
}

nlohmann::json node_json(const core::TreeNode& n, const QueryResult& report) {
    auto root = node_fields(n, report);
    std::vector<std::pair<const core::TreeNode*, nlohmann::json*>> pending{{&n, &root}};
    while (!pending.empty()) {
        const auto [node, value] = pending.back();
        pending.pop_back();
        auto& children = (*value)["children"].get_ref<nlohmann::json::array_t&>();
        children.reserve(node->children.size());
        for (const auto& child : node->children) children.push_back(node_fields(child, report));
        for (std::size_t i = 0; i < node->children.size(); ++i) {
            pending.emplace_back(&node->children[i], &children[i]);
        }
    }
    return root;
}

nlohmann::json result_json(const QueryResult& report) {
    nlohmann::json roots = nlohmann::json::array();
    for (const auto& r : report.roots) {
        roots.push_back(node_json(r, report));
    }
    nlohmann::json show = nlohmann::json::array();
    for (const auto& col : report.query.show) {
        show.push_back(col);
    }
    nlohmann::json result{
        {"platform", report.platform},
        {"query",
         {{"kind", report.query.kind},
          {"pid", opt_u32(report.query.pid)},
          {"name", opt_str(report.query.name)},
          {"ancestors", report.query.ancestors},
          {"show", std::move(show)},
          {"format", report.query.format},
          {"watch", report.query.watch},
          {"once", report.query.once},
          {"interval", opt_str(report.query.interval)}}},
        {"process_count", report.process_count},
        {"truncated", report.truncated},
        {"target_truncated", report.target_truncated},
    };
    if (report.minimal) result["query"]["minimal"] = true;
    if (!report.minimal || report.query.format == "dot") result["dot"] = report.dot;
    result["roots"] = std::move(roots);
    return result;
}

void write_pids(std::ostream& out, const core::TreeNode& n) {
    std::vector<const core::TreeNode*> pending{&n};
    while (!pending.empty() && out) {
        const auto* node = pending.back();
        pending.pop_back();
        out << node->proc.pid << '\n';
        for (auto child = node->children.rbegin(); child != node->children.rend(); ++child) {
            pending.push_back(&*child);
        }
    }
}

void append_col(std::ostream& out, std::string_view value) {
    if (!value.empty()) {
        out << "  " << xutils::display_field(value);
    }
}

void append_show_columns(std::ostream& out, const core::TreeNode& n, bool windows,
                         const std::vector<core::ShowColumn>& cols, bool verbose) {
    bool has_path = false;
    for (auto c : cols) {
        if (c == core::ShowColumn::Path) {
            has_path = true;
            break;
        }
    }
    const auto& path = windows ? n.proc.exe_path : n.proc.exe;
    if (verbose && !has_path && path && !path->empty()) {
        append_col(out, *path);
    }
    for (auto c : cols) {
        switch (c) {
            case core::ShowColumn::Path:
                if (path && !path->empty()) {
                    append_col(out, *path);
                }
                break;
            case core::ShowColumn::Memory:
                if (n.proc.memory) {
                    append_col(out, std::to_string(*n.proc.memory));
                }
                break;
            case core::ShowColumn::User:
                if (n.proc.user && !n.proc.user->empty()) {
                    append_col(out, *n.proc.user);
                }
                break;
        }
    }
}

void write_tree_line(std::ostream& out, const core::TreeNode& root, const std::string& root_prefix, bool root_last, bool root_is_root,
                     bool color, bool verbose, bool windows, const QuerySpec& query,
                     const std::vector<core::ShowColumn>& show) {
    // 只保存当前路径的缩进，避免深宽混合树把完整前缀复制到每个待访问兄弟。
    struct Frame {
        const core::TreeNode* node;
        std::size_t prefix_size;
        bool last;
        bool is_root;
        bool entered = false;
        std::size_t next = 0;
    };
    std::string prefix = root_prefix;
    std::vector<Frame> pending{{&root, prefix.size(), root_last, root_is_root}};
    while (!pending.empty() && out) {
        auto& frame = pending.back();
        const auto& n = *frame.node;
        if (frame.entered) {
            if (frame.next == n.children.size()) {
                prefix.resize(frame.prefix_size);
                pending.pop_back();
            } else {
                const auto index = frame.next++;
                pending.push_back({&n.children[index], prefix.size(), index + 1 == n.children.size(), false});
            }
            continue;
        }
        frame.entered = true;
        const bool last = frame.last;
        const bool is_root = frame.is_root;
        if (!is_root) {
            out << prefix << (last ? "└── " : "├── ");
        }
        bool highlight = false;
        if (color) {
            if (query.kind == "all") {
                highlight = is_root;
            } else if (query.pid) {
                highlight = n.proc.pid == *query.pid;
            } else if (query.name) {
                highlight = core::name_matches(n.proc.name, *query.name, windows);
            }
        }
        if (highlight) out << "\x1b[32m";
        out << xutils::display_field(n.proc.name);
        if (highlight) out << "\x1b[0m";
        out << " [" << n.proc.pid << "]";
        append_show_columns(out, n, windows, show, verbose);
        out << '\n';

        if (!is_root) prefix += last ? "    " : "│   ";
    }
}

}  // namespace

void write_error_envelope(std::ostream& out, std::string_view code, std::string_view message, bool compact) {
    dump(out, envelope(false, nullptr, ErrorInfo{std::string(code), std::string(message)}), compact);
}

void write_query(std::ostream& out, std::ostream& err, const QueryResult& report, const RenderOptions& opts) {
    const bool compact = opts.jsonl;
    if (opts.json) {
        if (report.exit_code != 0) {
            dump(out, envelope(false, nullptr, report.error), compact);
            return;
        }
        dump(out, envelope(true, result_json(report), std::nullopt), compact);
        return;
    }

    if (report.exit_code != 0) {
        if (report.error) {
            err << "proctree: " << xutils::display_field(report.error->message) << '\n';
        }
        return;
    }

    if (!opts.quiet) {
        if (report.target_truncated) {
            err << "proctree: 有匹配目标位于更深层，请增大 --depth 或去掉深度限制。\n";
        }
        if (report.diagnostics) write_status(err, report);
        for (const auto& w : report.warnings) {
            err << "proctree: " << xutils::display_field(w) << '\n';
        }
    }
    if (opts.verbose > 1) {
        err << "process_count=" << report.process_count << " platform=" << report.platform << '\n';
    }

    if (opts.quiet) {
        for (const auto& root : report.roots) {
            write_pids(out, root);
        }
        return;
    }
    if (opts.format == core::OutputFormat::Dot) {
        out << report.dot;
        return;
    }

    const bool color = color_on(opts);
    const bool windows = report.platform == "windows";
    const bool verbose_path = opts.verbose > 0;
    for (const auto& root : report.roots) {
        write_tree_line(out, root, "", true, true, color, verbose_path, windows, report.query, opts.show);
    }
}

}  // namespace proctree::output
