#include "envelope.hpp"

#include "version.hpp"

#include <nlohmann/json.hpp>

#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

#include <cstdlib>
#include <cstdint>

namespace proctree::output {
namespace {

nlohmann::json error_json(const ErrorInfo& e) {
    return nlohmann::json{{"code", e.code}, {"message", e.message}};
}

nlohmann::json envelope(bool ok, const nlohmann::json& result, const std::optional<ErrorInfo>& err) {
    nlohmann::json body;
    body["tool"] = proctree::kToolName;
    body["version"] = proctree::kToolVersion;
    body["command"] = "proctree";
    body["ok"] = ok;
    body["result"] = result;
    if (err) {
        body["error"] = error_json(*err);
    } else {
        body["error"] = nullptr;
    }
    return body;
}

void dump(std::ostream& out, const nlohmann::json& body) {
    out << body.dump(2, ' ', false, nlohmann::json::error_handler_t::replace) << '\n';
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

nlohmann::json node_json(const core::TreeNode& n) {
    nlohmann::json j;
    j["pid"] = n.proc.pid;
    j["ppid"] = n.proc.ppid;
    j["name"] = n.proc.name;
    j["exe_path"] = opt_str(n.proc.exe_path);
    j["session_id"] = opt_int(n.proc.session_id);
    j["thread_count"] = opt_int(n.proc.thread_count);
    j["wow64"] = opt_bool(n.proc.wow64);
    j["state"] = opt_str(n.proc.state);
    j["uid"] = opt_int(n.proc.uid);
    j["cmdline"] = opt_str(n.proc.cmdline);
    j["exe"] = opt_str(n.proc.exe);
    nlohmann::json kids = nlohmann::json::array();
    for (const auto& c : n.children) {
        kids.push_back(node_json(c));
    }
    j["children"] = std::move(kids);
    return j;
}

nlohmann::json result_json(const QueryResult& report) {
    nlohmann::json roots = nlohmann::json::array();
    for (const auto& r : report.roots) {
        roots.push_back(node_json(r));
    }
    return nlohmann::json{
        {"platform", report.platform},
        {"query",
         {{"kind", report.query.kind},
          {"pid", opt_u32(report.query.pid)},
          {"name", opt_str(report.query.name)},
          {"ancestors", report.query.ancestors}}},
        {"process_count", report.process_count},
        {"truncated", report.truncated},
        {"roots", std::move(roots)},
    };
}

void write_pids(std::ostream& out, const core::TreeNode& n) {
    out << n.proc.pid << '\n';
    for (const auto& c : n.children) {
        write_pids(out, c);
    }
}

void write_tree_line(std::ostream& out, const core::TreeNode& n, const std::string& prefix, bool last, bool is_root,
                     bool color, bool verbose, bool windows, const QuerySpec& query) {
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
    if (highlight) {
        out << "\x1b[32m" << n.proc.name << "\x1b[0m";
    } else {
        out << n.proc.name;
    }
    out << " [" << n.proc.pid << "]";
    if (verbose) {
        const auto& path = windows ? n.proc.exe_path : n.proc.exe;
        if (path && !path->empty()) {
            out << "  " << *path;
        }
    }
    out << '\n';

    const std::string child_prefix = is_root ? std::string() : prefix + (last ? "    " : "│   ");
    for (std::size_t i = 0; i < n.children.size(); ++i) {
        write_tree_line(out, n.children[i], child_prefix, i + 1 == n.children.size(), false, color, verbose, windows,
                        query);
    }
}

}  // namespace

void write_error_envelope(std::ostream& out, std::string_view code, std::string_view message) {
    dump(out, envelope(false, nullptr, ErrorInfo{std::string(code), std::string(message)}));
}

void write_query(std::ostream& out, std::ostream& err, const QueryResult& report, const RenderOptions& opts) {
    if (opts.json) {
        if (report.exit_code != 0) {
            dump(out, envelope(false, nullptr, report.error));
            return;
        }
        dump(out, envelope(true, result_json(report), std::nullopt));
        return;
    }

    if (report.exit_code != 0) {
        if (report.error) {
            err << "proctree: " << report.error->message << '\n';
        }
        return;
    }

    if (!opts.quiet) {
        for (const auto& w : report.warnings) {
            err << "proctree: " << w << '\n';
        }
    }
    if (opts.verbose > 1) {
        err << "process_count=" << report.process_count << " platform=" << report.platform << '\n';
    }

    const bool color = color_on(opts);
    const bool windows = report.platform == "windows";
    const bool verbose_path = opts.verbose > 0;
    for (const auto& root : report.roots) {
        if (opts.quiet) {
            write_pids(out, root);
        } else {
            write_tree_line(out, root, "", true, true, color, verbose_path, windows, report.query);
        }
    }
}

}  // namespace proctree::output
