#include "envelope.hpp"

#include "core/fsx.hpp"
#include "version.hpp"

#include <nlohmann/json.hpp>

#ifdef _WIN32
#include <io.h>
#else
#include <unistd.h>
#endif

#include <cstdlib>
#include <cstddef>
#include <sstream>
#include <vector>

namespace hashx::output {
namespace {

nlohmann::json error_json(const ErrorInfo& e) {
    return nlohmann::json{{"code", e.code}, {"message", e.message}};
}

nlohmann::json envelope(std::string_view command, bool ok, const nlohmann::json& result,
                        const std::optional<ErrorInfo>& err) {
    nlohmann::json body;
    body["tool"] = hashx::kToolName;
    body["version"] = hashx::kToolVersion;
    body["command"] = command;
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

nlohmann::json file_entry_json(const FileEntry& f) {
    nlohmann::json j;
    j["path"] = f.path;
    if (f.size) {
        j["size"] = *f.size;
    } else {
        j["size"] = nullptr;
    }
    if (f.hash) {
        j["hash"] = *f.hash;
    } else {
        j["hash"] = nullptr;
    }
    j["ok"] = f.ok;
    if (f.error) {
        j["error"] = error_json(*f.error);
    } else {
        j["error"] = nullptr;
    }
    return j;
}

}  // namespace

void write_error_envelope(std::ostream& out, std::string_view command, std::string_view code,
                          std::string_view message) {
    dump(out, envelope(command, false, nullptr, ErrorInfo{std::string(code), std::string(message)}));
}

void write_hash(std::ostream& out, std::ostream& err, const HashReport& report, const RenderOptions& opts) {
    if (report.suppress_result) {
        if (opts.json) {
            dump(out, envelope("hash", false, nullptr, report.error));
        } else if (report.error) {
            err << "hashx: " << report.error->message << '\n';
        }
        return;
    }
    if (opts.json) {
        nlohmann::json result;
        result["algorithm"] = report.algorithm;
        result["files"] = nlohmann::json::array();
        for (const auto& f : report.files) {
            result["files"].push_back(file_entry_json(f));
        }
        dump(out, envelope("hash", report.exit_code == 0, result, report.error));
        return;
    }
    for (const auto& f : report.files) {
        if (!f.ok) {
            err << "hashx: " << (f.error ? f.error->message : "失败") << '\n';
            continue;
        }
        if (opts.quiet) {
            out << *f.hash << '\n';
        } else {
            out << *f.hash << "  " << f.path << '\n';
        }
    }
    (void)err;
}

void write_compare(std::ostream& out, std::ostream& err, const CompareReport& report, const RenderOptions& opts) {
    auto side_json = [](const CompareSide& s) {
        nlohmann::json j{{"path", s.path}, {"size", s.size}};
        if (s.hash) {
            j["hash"] = *s.hash;
        } else {
            j["hash"] = nullptr;
        }
        return j;
    };
    auto hash_text = [](const std::optional<std::string>& h) -> std::string {
        return h ? *h : "-";
    };

    if (opts.json) {
        nlohmann::json result = nullptr;
        if (report.left && report.right && report.equal) {
            result = nlohmann::json{
                {"algorithm", report.algorithm},
                {"left", side_json(*report.left)},
                {"right", side_json(*report.right)},
                {"equal", *report.equal},
            };
        }
        dump(out, envelope("compare", report.exit_code == 0, result, report.error));
        return;
    }
    if (report.exit_code == 0 || (report.equal && !*report.equal && report.exit_code == 1)) {
        if (!opts.quiet) {
            out << (*report.equal ? "equal" : "not equal") << '\n';
        }
        if (opts.verbose > 0 && !opts.quiet && report.left && report.right) {
            err << "left  size=" << report.left->size << " hash=" << hash_text(report.left->hash) << '\n';
            err << "right size=" << report.right->size << " hash=" << hash_text(report.right->hash) << '\n';
        }
        return;
    }
    if (report.error) {
        err << "hashx: " << report.error->message << '\n';
    }
}

void write_manifest(std::ostream& out, std::ostream& err, const ManifestReport& report, const RenderOptions& opts) {
    if (opts.json) {
        nlohmann::json result = nullptr;
        if (report.exit_code != 2 && report.exit_code != 3 && report.exit_code != 4 && report.exit_code != 5) {
            result = nlohmann::json{
                {"schema", report.schema},
                {"algorithm", report.algorithm},
                {"root", report.root},
                {"file_count", static_cast<int>(report.files.size())},
                {"files", nlohmann::json::array()},
                {"errors", nlohmann::json::array()},
            };
            for (const auto& f : report.files) {
                result["files"].push_back({{"path", f.path}, {"size", f.size}, {"hash", f.hash}});
            }
            for (const auto& e : report.errors) {
                result["errors"].push_back({{"path", e.path}, {"code", e.code}, {"message", e.message}});
            }
        }
        dump(out, envelope("manifest", report.exit_code == 0, result, report.error));
        return;
    }
    if (report.exit_code == 4 || report.exit_code == 5 || report.exit_code == 3 || report.exit_code == 2) {
        if (report.error) {
            err << "hashx: " << report.error->message << '\n';
        }
        return;
    }
    for (const auto& f : report.files) {
        out << f.hash << "  " << f.path << '\n';
    }
    for (const auto& e : report.errors) {
        err << "hashx: " << e.message << '\n';
    }
    if (!opts.quiet && opts.verbose > 0) {
        err << "files=" << report.files.size() << " algorithm=" << report.algorithm << " root=" << report.root << '\n';
    }
}

void write_verify(std::ostream& out, std::ostream& err, const VerifyReport& report, const RenderOptions& opts) {
    const bool null_result = report.suppress_result || report.exit_code == 2 || report.exit_code == 3 ||
                             report.exit_code == 4 || report.exit_code == 5;
    if (opts.json) {
        nlohmann::json result = nullptr;
        if (!null_result) {
            result = {
                {"algorithm", report.algorithm},
                {"manifest", report.manifest},
                {"root", report.root},
                {"checked", report.checked},
                {"matched", report.matched},
                {"mismatched", report.mismatched},
                {"missing", report.missing},
                {"errored", report.errored},
                {"extra", report.extra},
                {"files", nlohmann::json::array()},
            };
            for (const auto& f : report.files) {
                nlohmann::json row{{"path", f.path}, {"status", f.status}};
                row["expected"] = f.expected ? nlohmann::json(*f.expected) : nlohmann::json(nullptr);
                row["actual"] = f.actual ? nlohmann::json(*f.actual) : nlohmann::json(nullptr);
                row["error"] = f.error ? error_json(*f.error) : nlohmann::json(nullptr);
                result["files"].push_back(std::move(row));
            }
        }
        dump(out, envelope("verify", report.exit_code == 0, result, report.error));
        return;
    }
    if (null_result) {
        if (report.error) {
            err << "hashx: " << report.error->message << '\n';
        }
        return;
    }
    const bool color = color_on(opts);
    for (const auto& f : report.files) {
        const bool match = f.status == "match";
        if (opts.quiet && match) {
            continue;
        }
        if (opts.quiet && !match) {
            out << f.path << '\n';
            continue;
        }
        const char* label = match ? "OK" : "FAILED";
        if (color) {
            out << f.path << ": " << (match ? "\x1b[32mOK\x1b[0m" : "\x1b[31mFAILED\x1b[0m") << '\n';
        } else {
            out << f.path << ": " << label << '\n';
        }
        if (!match && opts.verbose > 0 && !opts.quiet) {
            if (f.expected) {
                err << "  expected=" << *f.expected << '\n';
            }
            if (f.actual) {
                err << "  actual=" << *f.actual << '\n';
            }
            if (f.error) {
                err << "  " << f.error->message << '\n';
            }
        }
    }
}

void write_duplicates(std::ostream& out, std::ostream& err, const DuplicatesReport& report, const RenderOptions& opts) {
    if (opts.json) {
        nlohmann::json result = nullptr;
        if (report.exit_code != 2 && report.exit_code != 3 && report.exit_code != 4 && report.exit_code != 5) {
            result = nlohmann::json{
                {"algorithm", report.algorithm},
                {"root", report.root},
                {"quick", report.quick},
                {"group_count", static_cast<int>(report.groups.size())},
                {"groups", nlohmann::json::array()},
                {"errors", nlohmann::json::array()},
            };
            for (const auto& g : report.groups) {
                result["groups"].push_back({{"hash", g.hash}, {"paths", g.paths}});
            }
            for (const auto& e : report.errors) {
                result["errors"].push_back({{"path", e.path}, {"code", e.code}, {"message", e.message}});
            }
        }
        dump(out, envelope("duplicates", report.exit_code == 0, result, report.error));
        return;
    }
    if (report.exit_code == 4 || report.exit_code == 5 || report.exit_code == 3 || report.exit_code == 2) {
        if (report.error) {
            err << "hashx: " << report.error->message << '\n';
        }
        return;
    }
    for (std::size_t i = 0; i < report.groups.size(); ++i) {
        if (i > 0) {
            out << '\n';
        }
        out << report.groups[i].hash << '\n';
        for (const auto& p : report.groups[i].paths) {
            out << p << '\n';
        }
    }
    for (const auto& e : report.errors) {
        err << "hashx: " << e.message << '\n';
    }
    if (!opts.quiet && opts.verbose > 0) {
        err << "groups=" << report.groups.size() << " algorithm=" << report.algorithm << " root=" << report.root
            << '\n';
    }
}

void write_diff(std::ostream& out, std::ostream& err, const DiffReport& report, const RenderOptions& opts) {
    if (opts.json) {
        nlohmann::json result = nullptr;
        if (report.exit_code != 2 && report.exit_code != 3 && report.exit_code != 4 && report.exit_code != 5) {
            result = nlohmann::json{
                {"algorithm", report.algorithm},
                {"left", report.left},
                {"right", report.right},
                {"added", report.added},
                {"removed", report.removed},
                {"changed", nlohmann::json::array()},
                {"errors", nlohmann::json::array()},
            };
            for (const auto& c : report.changed) {
                result["changed"].push_back(
                    {{"path", c.path}, {"left_hash", c.left_hash}, {"right_hash", c.right_hash}});
            }
            for (const auto& e : report.errors) {
                result["errors"].push_back({{"path", e.path}, {"code", e.code}, {"message", e.message}});
            }
        }
        dump(out, envelope("diff", report.exit_code == 0, result, report.error));
        return;
    }
    if (report.exit_code == 4 || report.exit_code == 5 || report.exit_code == 3 || report.exit_code == 2) {
        if (report.error) {
            err << "hashx: " << report.error->message << '\n';
        }
        return;
    }
    bool first_group = true;
    const auto emit_group = [&](const char* name, const std::vector<std::string>& paths) {
        if (paths.empty()) {
            return;
        }
        if (!first_group) {
            out << '\n';
        }
        first_group = false;
        out << name << '\n';
        for (const auto& p : paths) {
            out << p << '\n';
        }
    };
    emit_group("added", report.added);
    emit_group("removed", report.removed);
    std::vector<std::string> changed_paths;
    changed_paths.reserve(report.changed.size());
    for (const auto& c : report.changed) {
        changed_paths.push_back(c.path);
    }
    emit_group("changed", changed_paths);
    for (const auto& e : report.errors) {
        err << "hashx: " << e.message << '\n';
    }
    if (!opts.quiet && opts.verbose > 0) {
        err << "added=" << report.added.size() << " removed=" << report.removed.size()
            << " changed=" << report.changed.size() << " algorithm=" << report.algorithm << " left=" << report.left
            << " right=" << report.right << '\n';
    }
}

namespace {

ParsedManifest fail_manifest(std::string message) {
    ParsedManifest parsed;
    parsed.error_code = "invalid_manifest";
    parsed.error_message = std::move(message);
    return parsed;
}

ParsedManifest parse_manifest_object(const nlohmann::json& j) {
    if (!j.is_object()) {
        return fail_manifest("清单不是 hashx manifest envelope");
    }
    if (!j.contains("tool") || !j.contains("command")) {
        return fail_manifest("清单不是 hashx manifest envelope");
    }
    if (!j["tool"].is_string() || !j["command"].is_string()) {
        return fail_manifest("清单字段类型无效");
    }
    if (j["tool"].get<std::string>() != "hashx" || j["command"].get<std::string>() != "manifest") {
        return fail_manifest("清单不是 hashx manifest envelope");
    }
    if (!j.contains("result")) {
        return fail_manifest("清单缺少 result");
    }
    if (!j["result"].is_object()) {
        return fail_manifest("清单字段类型无效");
    }
    const auto& r = j["result"];
    if (!r.contains("schema")) {
        return fail_manifest("清单 schema 不是 hashx/manifest/v1");
    }
    if (!r["schema"].is_string()) {
        return fail_manifest("清单字段类型无效");
    }
    if (r["schema"].get<std::string>() != "hashx/manifest/v1") {
        return fail_manifest("清单 schema 不是 hashx/manifest/v1");
    }

    ParsedManifest parsed;
    parsed.report.schema = "hashx/manifest/v1";
    if (r.contains("algorithm")) {
        if (!r["algorithm"].is_string()) {
            return fail_manifest("清单字段类型无效");
        }
        parsed.report.algorithm = r["algorithm"].get<std::string>();
    } else {
        parsed.report.algorithm = "sha256";
    }
    if (r.contains("root")) {
        if (!r["root"].is_string()) {
            return fail_manifest("清单字段类型无效");
        }
        parsed.report.root = r["root"].get<std::string>();
    }
    if (r.contains("files")) {
        if (!r["files"].is_array()) {
            return fail_manifest("清单字段类型无效");
        }
        for (const auto& f : r["files"]) {
            if (!f.is_object()) {
                return fail_manifest("清单 files 项不是对象");
            }
            if (!f.contains("path") || !f["path"].is_string()) {
                return fail_manifest("清单字段类型无效");
            }
            const auto path = f["path"].get<std::string>();
            if (!core::is_json_manifest_relative_path(path)) {
                return fail_manifest("清单 path 不是非空相对路径");
            }
            ManifestFileJson row;
            row.path = path;
            if (f.contains("size")) {
                if (!f["size"].is_number_unsigned()) {
                    return fail_manifest("清单字段类型无效");
                }
                row.size = f["size"].get<std::uint64_t>();
            }
            if (f.contains("hash")) {
                if (!f["hash"].is_string()) {
                    return fail_manifest("清单字段类型无效");
                }
                row.hash = f["hash"].get<std::string>();
            }
            parsed.report.files.push_back(std::move(row));
        }
    }
    parsed.ok = true;
    return parsed;
}

}  // namespace

ParsedManifest parse_manifest_envelope(std::string_view json_text) {
    nlohmann::json j;
    try {
        j = nlohmann::json::parse(json_text.begin(), json_text.end());
    } catch (const nlohmann::json::exception& e) {
        return fail_manifest(std::string("清单不是合法 JSON：") + e.what());
    }
    try {
        return parse_manifest_object(j);
    } catch (const nlohmann::json::exception&) {
        // 类型不匹配时 nlohmann 会抛 type_error / out_of_range；一律收成 invalid_manifest。
        return fail_manifest("清单字段类型无效");
    }
}

}  // namespace hashx::output
