#define _CRT_SECURE_NO_WARNINGS

#include "envelope.hpp"

#include "version.hpp"

#include <nlohmann/json.hpp>

#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

#include <cstdlib>

namespace ownx::output {
namespace {

nlohmann::json error_json(const ErrorInfo& e) {
    return nlohmann::json{{"code", e.code}, {"message", e.message}};
}

nlohmann::json envelope(bool ok, const nlohmann::json& result, const std::optional<ErrorInfo>& err) {
    nlohmann::json body;
    body["tool"] = ownx::kToolName;
    body["version"] = ownx::kToolVersion;
    body["command"] = "ownx";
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

nlohmann::json result_json(const QueryResult& report) {
    nlohmann::json listeners = nlohmann::json::array();
    for (const auto& l : report.listeners) {
        listeners.push_back(nlohmann::json{
            {"pid", l.pid},
            {"name", l.name},
            {"address", l.address},
            {"family", l.family},
        });
    }
    return nlohmann::json{
        {"platform", report.platform},
        {"port", report.port},
        {"listener_count", report.listener_count},
        {"listeners", std::move(listeners)},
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
            err << "ownx: " << report.error->message << '\n';
        }
        return;
    }

    if (!opts.quiet && opts.verbose > 1) {
        err << "listener_count=" << report.listener_count << " platform=" << report.platform << '\n';
    }

    const bool with_name = !opts.quiet;
    const bool with_addr = !opts.quiet && opts.verbose > 0;
    const bool color = with_name && color_on(opts);
    for (const auto& l : report.listeners) {
        out << l.pid;
        if (with_name) {
            out << '\t';
            if (color) {
                out << "\x1b[32m" << l.name << "\x1b[0m";
            } else {
                out << l.name;
            }
        }
        if (with_addr) {
            out << '\t' << l.address;
        }
        out << '\n';
    }
}

}  // namespace ownx::output
