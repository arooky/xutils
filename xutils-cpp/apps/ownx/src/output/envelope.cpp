#define _CRT_SECURE_NO_WARNINGS

#include "envelope.hpp"
#include "evidence.hpp"

#include "version.hpp"
#include "core/exit_codes.hpp"

#include <nlohmann/json.hpp>

#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

#include <cstdlib>
#include <string>
#include <unordered_set>

namespace ownx::output {
namespace {

struct Observation {
    const char* status;
    const char* scope;
    bool limited;
    std::string reason;
    const char* summary;
};

const char* query_scope(QueryKind kind) {
    switch (kind) {
        case QueryKind::Port: return "tcp_listeners";
        case QueryKind::Udp: return "udp_bindings";
        case QueryKind::File: return "file_holders";
        case QueryKind::Dll: return "module_holders";
        case QueryKind::Pid: return "process_listeners";
        case QueryKind::Socket: return "process_sockets";
        case QueryKind::Files: return "open_files";
        case QueryKind::Maps: return "file_mappings";
        case QueryKind::Service: return "service_main";
    }
    return "unknown";
}

bool no_match(std::string_view code) {
    return code == "no_listener" || code == "no_holder" || code == "no_socket" ||
           code == "no_file" || code == "no_mapping" || code == "not_running";
}

Observation describe(const QueryResult& r) {
    const std::string code = r.error ? r.error->code : "";
    const auto* scope = query_scope(r.kind);
    if (r.exit_code != 0 && !no_match(code) && r.gap != core::Gap::Owner) {
        const bool limited = code == "permission_denied" || code == "io_error" || code == "unsupported_platform";
        return {"unknown", scope, limited, code, "查询未完成，无法确认"};
    }
    auto gap = r.gap;
    if (r.visibility_limited) core::note_gap(gap, core::Gap::PartialRead);
    const char* reason = "visible_scope";
    switch (gap) {
        case core::Gap::None: break;
        case core::Gap::PartialRead: reason = "partial_read"; break;
        case core::Gap::Permission: reason = "permission_denied"; break;
        case core::Gap::Timeout: reason = "module_timeout"; break;
        case core::Gap::Owner: reason = "owner_unknown"; break;
    }
    const bool limited = gap != core::Gap::None;
    if (r.exit_code == 0) {
        return {"observed", scope, limited, reason, limited ? "已见匹配项，观察受限，结果可能不全" : "已见匹配项，仅代表本次可见范围"};
    }
    if (limited) {
        return {"unknown", scope, true, reason, gap == core::Gap::Owner ?
                "已见资源记录，无法确认持有进程" : "观察受限，无法确认是否存在匹配项"};
    }
    return {"not_observed", scope, false, reason, "本次可见范围内未见匹配项"};
}

nlohmann::json error_json(const ErrorInfo& e) {
    return nlohmann::json{{"code", e.code}, {"message", e.message}};
}

nlohmann::json envelope(const char* command, bool ok, const nlohmann::json& result,
                        const std::optional<ErrorInfo>& err) {
    nlohmann::json body;
    body["tool"] = ownx::kToolName;
    body["version"] = ownx::kToolVersion;
    // 用 const char* 赋 command：MSVC 下 nlohmann 对 string_view/std::string
    // 赋值会把 "ownx"/"file" 序列化成 "\u0000wnx"/"\u0000ile"。
    body["command"] = command == nullptr ? "ownx" : command;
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

const char* json_command_cstr(std::string_view command) {
    if (command == "file") {
        return "file";
    }
    if (command == "dll") {
        return "dll";
    }
    if (command == "pid") {
        return "pid";
    }
    if (command == "service") {
        return "service";
    }
    if (command == "udp") {
        return "udp";
    }
    if (command == "socket") {
        return "socket";
    }
    if (command == "maps") {
        return "maps";
    }
    if (command == "files") {
        return "files";
    }
    return "ownx";
}

nlohmann::json endpoint_json(const core::Endpoint& ep) {
    nlohmann::json body;
    body["address"] = ep.address;
    body["port"] = ep.port;
    if (ep.scope_id) {
        body["scope_id"] = *ep.scope_id;
    } else {
        body["scope_id"] = nullptr;
    }
    return body;
}

nlohmann::json holders_json(const std::vector<core::HolderRecord>& holders) {
    nlohmann::json arr = nlohmann::json::array();
    for (const auto& h : holders) {
        arr.push_back(nlohmann::json{
            {"pid", h.pid},
            {"name", h.name},
        });
    }
    return arr;
}

nlohmann::json result_json(const QueryResult& report) {
    if (report.kind == QueryKind::File) {
        return nlohmann::json{
            {"platform", report.platform},
            {"path", report.path},
            {"holder_count", report.holder_count},
            {"holders", holders_json(report.holders)},
        };
    }
    if (report.kind == QueryKind::Dll) {
        return nlohmann::json{
            {"platform", report.platform},
            {"module", report.module},
            {"holder_count", report.holder_count},
            {"holders", holders_json(report.holders)},
        };
    }
    if (report.kind == QueryKind::Pid) {
        nlohmann::json listeners = nlohmann::json::array();
        for (const auto& l : report.pid_listeners) {
            listeners.push_back(nlohmann::json{
                {"port", l.port},
                {"proto", l.proto},
                {"address", l.address},
                {"family", l.family},
            });
        }
        return nlohmann::json{
            {"platform", report.platform},
            {"pid", report.pid},
            {"name", report.process_name},
            {"listener_count", report.listener_count},
            {"listeners", std::move(listeners)},
        };
    }
    if (report.kind == QueryKind::Service) {
        return nlohmann::json{
            {"platform", report.platform},
            {"service", report.service},
            {"pid", report.pid},
            {"name", report.process_name},
        };
    }
    if (report.kind == QueryKind::Maps) {
        nlohmann::json maps = nlohmann::json::array();
        for (const auto& rec : report.maps) {
            nlohmann::json item{{"path", rec.path}, {"start_address", core::mapping_address(rec.start)},
                                {"end_address", core::mapping_address(rec.end)},
                                {"mapped_bytes", rec.end - rec.start}};
            if (rec.deleted) item["deleted"] = true;
            maps.push_back(std::move(item));
        }
        return nlohmann::json{{"platform", report.platform}, {"pid", report.pid},
                              {"name", report.process_name}, {"maps", std::move(maps)}};
    }
    if (report.kind == QueryKind::Files) {
        nlohmann::json files = nlohmann::json::array();
        for (const auto& rec : report.files) {
            nlohmann::json item;
            item["path"] = rec.path;
            item["kind"] = rec.kind;
            if (rec.fd) {
                item["fd"] = *rec.fd;
            }
            if (rec.handle) {
                item["handle"] = *rec.handle;
            }
            if (rec.deleted) {
                item["deleted"] = true;
            }
            files.push_back(std::move(item));
        }
        return nlohmann::json{
            {"platform", report.platform},
            {"pid", report.pid},
            {"name", report.process_name},
            {"files", std::move(files)},
        };
    }
    if (report.kind == QueryKind::Socket) {
        nlohmann::json sockets = nlohmann::json::array();
        for (const auto& rec : report.sockets) {
            nlohmann::json item;
            item["proto"] = rec.proto;
            item["family"] = rec.family;
            item["local"] = endpoint_json(rec.local);
            if (rec.remote) {
                item["remote"] = endpoint_json(*rec.remote);
            } else {
                item["remote"] = nullptr;
            }
            if (rec.state) {
                item["state"] = *rec.state;
            } else {
                item["state"] = nullptr;
            }
            sockets.push_back(std::move(item));
        }
        return nlohmann::json{
            {"platform", report.platform},
            {"pid", report.pid},
            {"name", report.process_name},
            {"socket_count", report.socket_count},
            {"sockets", std::move(sockets)},
        };
    }
    if (report.kind == QueryKind::Udp) {
        nlohmann::json holders = nlohmann::json::array();
        for (const auto& h : report.udp_holders) {
            holders.push_back(nlohmann::json{
                {"pid", h.pid},
                {"name", h.name},
                {"proto", h.proto},
                {"address", h.address},
                {"family", h.family},
            });
        }
        return nlohmann::json{
            {"platform", report.platform},
            {"port", report.port},
            {"holder_count", report.holder_count},
            {"holders", std::move(holders)},
        };
    }

    nlohmann::json listeners = nlohmann::json::array();
    for (const auto& l : report.listeners) {
        listeners.push_back(nlohmann::json{
            {"pid", l.pid == 0 ? nlohmann::json(nullptr) : nlohmann::json(l.pid)},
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

void write_error_envelope(std::ostream& out, std::string_view command, std::string_view code,
                          std::string_view message) {
    dump(out, envelope(json_command_cstr(command), false, nullptr,
                       ErrorInfo{std::string(code), std::string(message)}));
}

void write_query(std::ostream& out, std::ostream& err, const QueryResult& report, const RenderOptions& opts) {
    const char* cmd = json_command_cstr(report.command);
    const bool keep_empty_model =
        (report.kind == QueryKind::Socket && report.error && report.error->code == "no_socket") ||
        (report.kind == QueryKind::Files && report.error && report.error->code == "no_file") ||
        (report.kind == QueryKind::Maps && report.error && report.error->code == "no_mapping");
    if (report.kind == QueryKind::Maps && !opts.quiet && opts.verbose > 0 &&
        (report.exit_code == 0 || keep_empty_model)) {
        err << "pid=" << report.pid << " platform=" << report.platform
            << " map_count=" << report.maps.size();
        if (opts.verbose > 1) err << " snapshot=non-atomic";
        err << '\n';
    }
    std::optional<Observation> diagnostic;
    auto error = report.error;
    std::optional<Evidence> evidence;
    if ((opts.diagnostics || opts.explain) && report.exit_code != core::kExitUsage) {
        diagnostic = describe(report);
        if (opts.explain) {
            const bool usable = !error || no_match(error->code) || report.unattributed_records > 0 ||
                                (report.kind == QueryKind::Port && report.gap == core::Gap::Owner &&
                                 !report.listeners.empty());
            evidence = explain_query(report, diagnostic->reason, usable);
        }
        if (diagnostic->limited && error && no_match(error->code)) {
            error->message = "可见范围内未见匹配项，部分信息读取受限，无法排除其他结果";
        }
    }
    if (opts.json) {
        const bool include_result = report.exit_code == 0 || keep_empty_model;
        auto body = envelope(cmd, report.exit_code == 0,
                             include_result ? result_json(report) : nlohmann::json(nullptr), error);
        if (report.visibility_limited) body["visibility"] = "limited";
        if (diagnostic) {
            const auto& d = *diagnostic;
            body["diagnostics"] = {{"observation", d.status}, {"scope", d.scope},
                                   {"limited", d.limited}, {"reason", d.reason}};
            if (evidence) {
                auto& item = body["diagnostics"]["evidence"];
                item = {{"source", nullptr}, {"matches", nullptr}, {"confirmed_pids", nullptr},
                        {"unresolved", nullptr}, {"explanation", evidence->explanation},
                        {"limitation", evidence->basis.limitation}};
                if (evidence->counts) {
                    item["source"] = evidence->basis.source;
                    item["matches"] = evidence->counts->matches;
                    item["confirmed_pids"] = evidence->counts->confirmed_pids;
                    item["unresolved"] = evidence->counts->unresolved;
                    if (report.kind == QueryKind::Port) {
                        auto& bindings = item["bindings"] = nlohmann::json::array();
                        for (const auto& [key, owners] : evidence->counts->bindings) {
                            bindings.push_back({{"family", key.first}, {"address", key.second},
                                                {"port", report.port}, {"confirmed_pids", owners.confirmed_pids},
                                                {"unresolved", owners.unresolved}});
                        }
                    }
                }
            }
        }
        dump(out, body);
        return;
    }

    if (diagnostic && !opts.quiet) {
        const auto& d = *diagnostic;
        err << "ownx: " << d.summary;
        if (d.reason == "permission_denied") err << "，权限不足";
        if (d.reason == "module_timeout") err << "，模块枚举超时";
        err << " (" << d.scope << ", " << d.reason << ")\n";
        if (evidence) {
            err << "ownx: " << evidence->explanation << "。";
            if (evidence->counts) {
                const auto& counts = *evidence->counts;
                err << "匹配 " << counts.matches << " 条，已确认 PID";
                if (counts.confirmed_pids.empty()) err << " 无";
                for (const auto pid : counts.confirmed_pids) err << ' ' << pid;
                err << "，未归属 " << counts.unresolved << " 条。";
            }
            err << evidence->basis.limitation << '\n';
            if (evidence->counts) {
                for (const auto& [key, owners] : evidence->counts->bindings) {
                    const auto& [family, address] = key;
                    err << "ownx: TCP ";
                    if (family == "ipv6") err << '[' << address << ']';
                    else err << address;
                    err << ':' << report.port << "  已确认 PID";
                    if (owners.confirmed_pids.empty()) err << " 无";
                    for (const auto pid : owners.confirmed_pids) err << ' ' << pid;
                    err << "，未归属 " << owners.unresolved << " 条\n";
                }
            }
        }
        if (d.limited && error && no_match(error->code)) return;
    }
    if (report.exit_code != 0) {
        if (error) {
            err << "ownx: " << error->message << '\n';
        }
        return;
    }

    if (report.visibility_limited && !opts.quiet && !diagnostic) {
        err << "ownx: 部分进程读取受限，仅列出已确认的持有者\n";
    }
    if (report.kind != QueryKind::Maps && !opts.quiet && opts.verbose > 1) {
        if (report.kind == QueryKind::File || report.kind == QueryKind::Dll ||
            report.kind == QueryKind::Udp) {
            err << "holder_count=" << report.holder_count << " platform=" << report.platform << '\n';
        } else if (report.kind == QueryKind::Service) {
            err << "pid=" << report.pid << " platform=" << report.platform << '\n';
        } else if (report.kind == QueryKind::Socket) {
            err << "pid=" << report.pid << " platform=" << report.platform
                << " socket_count=" << report.socket_count << '\n';
        } else if (report.kind == QueryKind::Files) {
            err << "pid=" << report.pid << " platform=" << report.platform
                << " file_count=" << report.files.size() << '\n';
        } else {
            err << "listener_count=" << report.listener_count << " platform=" << report.platform << '\n';
        }
    }

    if (report.kind == QueryKind::Maps) {
        const bool color = !opts.quiet && std::getenv("NO_COLOR") == nullptr && color_on(opts);
        for (const auto& rec : report.maps) {
            out << core::escape_table_text(rec.path);
            if (!opts.quiet) {
                out << '\t';
                if (color) out << "\x1b[32m";
                out << core::mapping_address(rec.start) << '-' << core::mapping_address(rec.end);
                if (color) out << "\x1b[0m";
                out << '\t' << rec.end - rec.start;
            }
            out << '\n';
        }
        return;
    }

    if (report.kind == QueryKind::Files) {
        const bool with_kind = !opts.quiet;
        const bool with_id = with_kind && opts.verbose > 0;
        const bool color = with_kind && color_on(opts);
        for (const auto& rec : report.files) {
            out << rec.path;
            if (with_kind) {
                out << '\t';
                if (color) {
                    out << "\x1b[32m" << rec.kind << "\x1b[0m";
                } else {
                    out << rec.kind;
                }
            }
            if (with_id) {
                if (rec.fd) {
                    out << '\t' << *rec.fd;
                } else if (rec.handle) {
                    out << '\t' << *rec.handle;
                }
            }
            out << '\n';
        }
        return;
    }

    if (report.kind == QueryKind::Socket) {
        const bool with_peer = !opts.quiet;
        const bool with_family = with_peer && opts.verbose > 0;
        const bool color = with_peer && color_on(opts);
        for (const auto& rec : report.sockets) {
            if (color) {
                out << "\x1b[32m" << rec.proto << "\x1b[0m";
            } else {
                out << rec.proto;
            }
            const bool ipv6 = rec.family == "ipv6";
            out << '\t' << core::format_socket_endpoint(rec.local, ipv6);
            if (with_peer) {
                out << '\t';
                if (rec.remote) {
                    out << core::format_socket_endpoint(*rec.remote, ipv6);
                } else {
                    out << '-';
                }
                out << '\t' << (rec.state ? *rec.state : "-");
                if (with_family) {
                    out << '\t' << rec.family;
                }
            }
            out << '\n';
        }
        return;
    }

    if (report.kind == QueryKind::Pid) {
        const bool with_proto = !opts.quiet;
        const bool with_addr = !opts.quiet && opts.verbose > 0;
        const bool color = with_proto && color_on(opts);
        for (const auto& l : report.pid_listeners) {
            out << l.port;
            if (with_proto) {
                out << '\t';
                if (color) {
                    out << "\x1b[32m" << l.proto << "\x1b[0m";
                } else {
                    out << l.proto;
                }
            }
            if (with_addr) {
                out << '\t' << l.address;
            }
            out << '\n';
        }
        return;
    }

    const bool with_name = !opts.quiet;
    const bool with_addr =
        !opts.quiet && opts.verbose > 0 && (report.kind == QueryKind::Port || report.kind == QueryKind::Udp);
    const bool color = with_name && color_on(opts);

    auto write_row = [&](std::uint32_t pid, const std::string& name, const std::string& address) {
        if (report.kind == QueryKind::Port && pid == 0) {
            out << "未确认";
        } else {
            out << pid;
        }
        if (with_name) {
            out << '\t';
            const auto text = core::escape_table_text(name);
            if (color) {
                out << "\x1b[32m" << text << "\x1b[0m";
            } else {
                out << text;
            }
        }
        if (with_addr) {
            out << '\t' << address;
        }
        out << '\n';
    };

    if (report.kind == QueryKind::File || report.kind == QueryKind::Dll) {
        for (const auto& h : report.holders) {
            write_row(h.pid, h.name, {});
        }
        return;
    }
    if (report.kind == QueryKind::Service) {
        write_row(report.pid, report.process_name, {});
        return;
    }
    if (report.kind == QueryKind::Udp) {
        for (const auto& h : report.udp_holders) {
            write_row(h.pid, h.name, h.address);
        }
        return;
    }
    if (opts.quiet) {
        std::unordered_set<std::uint32_t> seen;
        for (const auto& l : report.listeners) {
            if (l.pid != 0 && seen.insert(l.pid).second) out << l.pid << '\n';
        }
        return;
    }
    std::size_t unresolved = 0;
    for (const auto& l : report.listeners) {
        if (l.pid == 0) ++unresolved;
        write_row(l.pid, l.name, l.address);
    }
    if (unresolved && !opts.explain) {
        err << "ownx: 有 " << unresolved << " 条监听记录无法归属\n";
    }
}

}  // namespace ownx::output
