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

// 逐项格式化同一报告模型，不再次创建与输入规模等大的JSON数组。
std::string json_text(const nlohmann::json& value) {
    return value.dump(-1, ' ', false, nlohmann::json::error_handler_t::replace);
}
template<class WriteArrays>
void dump_result(std::ostream& out, std::string_view command, bool ok, const std::optional<ErrorInfo>& error,
                 const nlohmann::json& metadata, WriteArrays write_arrays) {
    const auto body = envelope(command, ok, nullptr, error);
    out << '{';
    bool field = false;
    for (const auto& [name, value] : body.items()) {
        if (field) out << ',';
        field = true; out << json_text(name) << ':';
        if (name != "result") { out << json_text(value); continue; }
        out << '{';
        bool property = false;
        for (const auto& [key, scalar] : metadata.items()) {
            if (property) out << ',';
            property = true; out << json_text(key) << ':' << json_text(scalar);
        }
        if (property) out << ',';
        write_arrays();
        out << '}';
    }
    out << "}\n";
}
template<class Rows, class Encode>
void json_array(std::ostream& out, std::string_view name, const Rows& rows, Encode encode) {
    out << json_text(name) << ":[";
    bool item = false;
    for (const auto& row : rows) {
        if (item) out << ',';
        item = true; out << json_text(encode(row));
    }
    out << ']';
}
template<class Rows, class Encode>
void dump_files(std::ostream& out, std::string_view command, bool ok, const std::optional<ErrorInfo>& error,
                const nlohmann::json& metadata, const Rows& rows, Encode encode) {
    dump_result(out, command, ok, error, metadata, [&] { json_array(out, "files", rows, encode); });
}
nlohmann::json skip_json(const ManifestSkipJson& error) {
    return {{"path", error.path}, {"code", error.code}, {"message", error.message}};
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
        if (opts.json) dump(out, envelope("hash", false, nullptr, report.error));
        else if (report.error) err << "hashx: " << report.error->message << '\n';
        return;
    }
    if (opts.json) {
        dump_files(out, "hash", report.exit_code == 0, report.error,
                   nlohmann::json{{"algorithm", report.algorithm}}, report.files, file_entry_json);
        return;
    }
    for (const auto& row : report.files) {
        if (!row.ok) { err << "hashx: " << (row.error ? row.error->message : "读取失败") << '\n'; continue; }
        out << *row.hash;
        if (!opts.quiet) out << "  " << row.path;
        out << '\n';
    }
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
        if (report.exit_code == 2 || report.exit_code == 3 || report.exit_code == 4 || report.exit_code == 5) {
            dump(out, envelope("manifest", false, nullptr, report.error)); return;
        }
        nlohmann::json metadata{{"schema", report.schema}, {"algorithm", report.algorithm}, {"root", report.root},
                                      {"file_count", report.files.size()}};
        if (report.schema == structure_schema) metadata["directory_count"] = report.directories.size();
        dump_result(out, "manifest", report.exit_code == 0, report.error, metadata, [&] {
            if (report.schema == structure_schema) {
                json_array(out, "directories", report.directories, [](const auto& path) { return nlohmann::json(path); });
                out << ',';
            }
            json_array(out, "files", report.files, [](const ManifestFileJson& row) {
                return nlohmann::json{{"path", row.path}, {"size", row.size}, {"hash", row.hash}}; });
            out << ','; json_array(out, "errors", report.errors, skip_json);
        });        return;
    }
    if (report.exit_code == 4 || report.exit_code == 5 || report.exit_code == 3 || report.exit_code == 2) {
        if (report.error) {
            err << "hashx: " << report.error->message << '\n';
        }
        return;
    }
    for (const auto& path : report.directories) out << "dir  " << path << "/\n";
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
        if (null_result) { dump(out, envelope("verify", false, nullptr, report.error)); return; }
        const nlohmann::json metadata{{"algorithm", report.algorithm}, {"manifest", report.manifest}, {"root", report.root},
            {"checked", report.checked}, {"matched", report.matched}, {"mismatched", report.mismatched},
            {"missing", report.missing}, {"errored", report.errored}, {"extra", report.extra}};
        dump_result(out, "verify", report.exit_code == 0, report.error, metadata, [&] {
            const auto encode = [](const VerifyFileJson& row) {
                return nlohmann::json{{"path", row.path}, {"status", row.status},
                                      {"error", row.error ? error_json(*row.error) : nlohmann::json(nullptr)}};
            };
            if (report.structure) {
                json_array(out, "directories", report.directories, encode);
                out << ',';
            }
            json_array(out, "files", report.files, [&](const VerifyFileJson& row) {
                auto item = encode(row);
                item["expected"] = row.expected ? nlohmann::json(*row.expected) : nlohmann::json(nullptr);
                item["actual"] = row.actual ? nlohmann::json(*row.actual) : nlohmann::json(nullptr);
                return item;
            });
        });
        return;
    }
    if (null_result) {
        if (report.error) {
            err << "hashx: " << report.error->message << '\n';
        }
        return;
    }
    const bool color = color_on(opts);
    const auto write_item = [&](const VerifyFileJson& f, const std::string& path) {
        const bool match = f.status == "match";
        if (opts.quiet && match) {
            return;
        }
        if (opts.quiet && !match) {
            out << path << '\n';
            return;
        }
        const char* label = match ? "OK" : "FAILED";
        if (color) {
            out << path << ": " << (match ? "\x1b[32mOK\x1b[0m" : "\x1b[31mFAILED\x1b[0m") << '\n';
        } else {
            out << path << ": " << label << '\n';
        }
        if (!match && opts.verbose > 0 && !opts.quiet) {
            // 详细诊断也能单独重定向。转义文件名中的引号、换行和控制字符。
            err << "hashx: " << nlohmann::json(path).dump(-1, ' ', false, nlohmann::json::error_handler_t::replace)
                << "：";
            if (f.status == "missing") err << "清单中的项目缺失";
            else if (f.status == "extra") err << "清单未收录此项";
            else if (f.status == "mismatch" && !f.error) err << "摘要不符";
            else if (f.status == "mismatch") err << "内容不符";
            else err << "无法核对";
            err << '\n';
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
    };
    for (const auto& d : report.directories) write_item(d, d.path + "/");
    for (const auto& f : report.files) write_item(f, f.path);
}

void write_duplicates(std::ostream& out, std::ostream& err, const DuplicatesReport& report, const RenderOptions& opts) {
    if (opts.json) {
        if (report.exit_code == 2 || report.exit_code == 3 || report.exit_code == 4 || report.exit_code == 5) {
            dump(out, envelope("duplicates", false, nullptr, report.error)); return;
        }
        const nlohmann::json metadata{{"algorithm", report.algorithm}, {"root", report.root}, {"quick", report.quick},
                                      {"group_count", report.groups.size()}};
        dump_result(out, "duplicates", report.exit_code == 0, report.error, metadata, [&] {
            out << "\"groups\":[";
            bool emitted = false;
            for (const auto& group : report.groups) {
                if (emitted) out << ',';
                emitted = true;
                out << "{\"hash\":" << json_text(group.hash) << ',';
                json_array(out, "paths", group.paths, [](const std::string& path) { return nlohmann::json(path); });
                out << '}';
            }
            out << "],"; json_array(out, "errors", report.errors, skip_json);
        });
        return;
    }    if (report.exit_code == 4 || report.exit_code == 5 || report.exit_code == 3 || report.exit_code == 2) {
        if (report.error) {
            err << "hashx: " << report.error->message << '\n';
        }
        return;
    }
    bool first = true;
    for (const auto& group : report.groups) {
        if (!first) out << '\n';
        first = false; out << group.hash << '\n';
        for (const auto& path : group.paths) out << path << '\n';
    }    for (const auto& e : report.errors) {
        err << "hashx: " << e.message << '\n';
    }
    if (!opts.quiet && opts.verbose > 0) {
        err << "groups=" << report.groups.size() << " algorithm=" << report.algorithm << " root=" << report.root
            << '\n';
    }
}

namespace {

// 分别扫描两侧有序分组，键相同时才报告一次。多对多候选既不配对，也不展开成笛卡尔积。
template<class Emit>
void rename_candidates(const OfflineDiff& diff, Emit emit) {
    auto a = diff.old_paths.begin(), b = diff.new_paths.begin();
    while (a != diff.old_paths.end() && b != diff.new_paths.end()) {
        if (a->hash < b->hash) ++a;
        else if (b->hash < a->hash) ++b;
        else {
            const auto pos = a->hash.find(':');
            emit(a->hash.substr(0, pos), a->hash.substr(pos + 1), a->paths, b->paths);
            ++a;
            ++b;
        }
    }
}
}  // namespace

void write_diff(std::ostream& out, std::ostream& err, const DiffReport& report, const RenderOptions& opts) {
    if (opts.json) {
        if (report.suppress_result || report.exit_code == 2 || report.exit_code == 3 || report.exit_code == 4 || report.exit_code == 5) {
            dump(out, envelope("diff", false, nullptr, report.error)); return;
        }
        nlohmann::json metadata{{"algorithm", report.algorithm}, {"left", report.left}, {"right", report.right}};
        if (report.offline) {
            const auto& diff = *report.offline;
            metadata["mode"] = "manifests";
            metadata["schema"] = diff.schema;
            metadata["added_count"] = report.added.size();
            metadata["removed_count"] = report.removed.size();
            metadata["changed_count"] = report.changed.size();
            metadata["unchanged_count"] = diff.unchanged;
            if (diff.schema == structure_schema) metadata["unchanged_directory_count"] = diff.unchanged_directories;
        }
        dump_result(out, "diff", report.exit_code == 0, report.error, metadata, [&] {
            const auto path = [](const std::string& value) { return nlohmann::json(value); };
            if (report.offline && report.offline->schema == structure_schema) {
                json_array(out, "added_directories", report.offline->added_directories, path); out << ',';
                json_array(out, "removed_directories", report.offline->removed_directories, path); out << ',';
            }
            if (report.offline && report.offline->renames) {
                out << "\"rename_candidates\":[";
                bool first = true;
                rename_candidates(*report.offline, [&](const auto& hash, const auto& size, const auto& old, const auto& now) {
                    if (!first) out << ',';
                    first = false;
                    out << "{\"hash\":" << json_text(hash) << ",\"size\":" << size << ',';
                    json_array(out, "removed", old, path); out << ',';
                    json_array(out, "added", now, path); out << '}';
                });
                out << "],";
            }
            json_array(out, "added", report.added, path); out << ',';
            json_array(out, "removed", report.removed, path); out << ',';
            json_array(out, "changed", report.changed, [](const ChangedFileJson& row) {
                return nlohmann::json{{"path", row.path}, {"left_hash", row.left_hash}, {"right_hash", row.right_hash}}; });
            out << ','; json_array(out, "errors", report.errors, skip_json);
        });
        return;
    }
    if (report.suppress_result || report.exit_code == 4 || report.exit_code == 5 || report.exit_code == 3 || report.exit_code == 2) {
        if (report.error) {
            err << "hashx: " << report.error->message << '\n';
        }
        return;
    }
    bool first_group = true;
    const auto emit_group = [&](const char* name, const auto& paths) {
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
    core::DiskRows<std::string> changed_paths;
    changed_paths.reserve(report.changed.size());
    for (const auto& c : report.changed) {
        changed_paths.push_back(c.path);
    }
    emit_group("changed", changed_paths);
    if (report.offline) {
        const auto& diff = *report.offline;
        emit_group("added_directories", diff.added_directories);
        emit_group("removed_directories", diff.removed_directories);
        if (diff.renames) {
            rename_candidates(diff, [&](const auto& hash, const auto& size, const auto& old, const auto& now) {
                out << "改名候选 " << hash << " (" << size << " 字节)\n";
                for (const auto& path : old) out << "  - " << path << '\n';
                for (const auto& path : now) out << "  + " << path << '\n';
            });
        }
        if (!opts.quiet) {
            out << "文件：新增 " << report.added.size() << "，删除 " << report.removed.size()
                << "，修改 " << report.changed.size() << "，未变 " << diff.unchanged << '\n';
            if (diff.schema == structure_schema) {
                out << "目录：新增 " << diff.added_directories.size() << "，删除 " << diff.removed_directories.size()
                    << "，未变 " << diff.unchanged_directories << '\n';
            }
        }
    }
    for (const auto& e : report.errors) {
        err << "hashx: " << e.message << '\n';
    }
    if (!opts.quiet && opts.verbose > 0) {
        err << "added=" << report.added.size() << " removed=" << report.removed.size()
            << " changed=" << report.changed.size() << " algorithm=" << report.algorithm << " left=" << report.left
            << " right=" << report.right << '\n';
    }
}

}  // namespace hashx::output
