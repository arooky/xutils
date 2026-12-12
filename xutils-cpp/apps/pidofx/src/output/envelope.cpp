#include "envelope.hpp"

#include "version.hpp"

#include <nlohmann/json.hpp>

#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

#include <cstdlib>

namespace pidofx::output {
namespace {

nlohmann::json error_json(const ErrorInfo& e) {
    return nlohmann::json{{"code", e.code}, {"message", e.message}};
}

nlohmann::json envelope(bool ok, const nlohmann::json& result, const std::optional<ErrorInfo>& err) {
    nlohmann::json body;
    body["tool"] = pidofx::kToolName;
    body["version"] = pidofx::kToolVersion;
    body["command"] = "pidofx";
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

const char* parent_status(const core::ProcessRecord& p) {
    return p.ppid_available ? "available" : "unavailable";
}

nlohmann::json result_json(const QueryResult& report) {
    nlohmann::json processes = nlohmann::json::array();
    for (const auto& p : report.processes) {
        nlohmann::json row{{"pid", p.pid}, {"name", p.name}};
        if (report.include_command_line) {
            row["command_line"] = p.command_line;
        }
        if (report.include_parent) {
            row["ppid"] = p.ppid;
            if (report.include_diagnostics) {
                row["ppid_status"] = parent_status(p);
            }
        }
        if (report.include_paths) {
            if (p.exe_path.empty()) {
                row["exe_path"] = nullptr;
            } else {
                row["exe_path"] = p.exe_path;
            }
        }
        if (report.include_started) {
            if (p.started_at.empty()) {
                row["started_at"] = nullptr;
            } else {
                row["started_at"] = p.started_at;
            }
        }
        if (report.include_memory) {
            if (p.rss_bytes) {
                row["rss_bytes"] = *p.rss_bytes;
            } else {
                row["rss_bytes"] = nullptr;
            }
        }
        processes.push_back(std::move(row));
    }
    return nlohmann::json{
        {"platform", report.platform},
        {"queries", report.queries},
        {"match_count", report.match_count},
        {"processes", std::move(processes)},
    };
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
            err << "pidofx: " << report.error->message << '\n';
        }
        return;
    }

    if (!opts.quiet && opts.verbose > 1) {
        err << "match_count=" << report.match_count << " platform=" << report.platform << '\n';
    }

    const bool with_name = !opts.quiet && opts.verbose > 0;
    const bool with_parent = !opts.quiet && report.include_parent;
    const bool with_paths = !opts.quiet && report.include_paths;
    const bool with_started = !opts.quiet && report.include_started;
    const bool with_memory = !opts.quiet && report.include_memory;
    const bool with_cmdline = with_name && report.include_command_line;
    const bool color = with_name && color_on(opts);
    for (const auto& p : report.processes) {
        out << p.pid;
        if (with_parent) {
            out << '\t' << p.ppid;
            if (report.include_diagnostics) {
                out << '\t' << parent_status(p);
            }
        }
        if (with_paths) {
            out << '\t' << p.exe_path;
        }
        if (with_started) {
            out << '\t' << p.started_at;
        }
        if (with_memory) {
            out << '\t';
            if (p.rss_bytes) {
                out << *p.rss_bytes;
            }
        }
        if (with_name) {
            out << '\t';
            if (color) {
                out << "\x1b[32m" << p.name << "\x1b[0m";
            } else {
                out << p.name;
            }
            if (with_cmdline) {
                out << '\t' << p.command_line;
            }
        }
        out << '\n';
    }
}

}  // namespace pidofx::output
