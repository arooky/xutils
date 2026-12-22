#include "envelope.hpp"
#include "core/fsx.hpp"
#include "core/algorithm.hpp"
#include <sstream>
#include <nlohmann/json.hpp>
#include <istream>
#include <vector>

namespace hashx::output {
namespace {
using Json = nlohmann::json;
struct ManifestSax final : nlohmann::json_sax<Json> {
    enum class Scope { root, result, files, row, directories, errors, ignored };
    struct Frame { Scope scope; std::string key; };
    std::vector<Frame> frames;
    Json metadata, row;
    core::DiskRows<ManifestFileJson> rows;
    core::DiskRows<std::string> directories;
    std::string row_error, syntax_error;
    bool missing_size = false, duplicate = false, skipped = false, bad_directory = false;

    void scalar(Json value) {
        if (frames.empty()) { metadata = std::move(value); return; }
        const auto& parent = frames.back();
        const auto& key = parent.key;
        const auto assign = [&](Json& target) {
            if (target.contains(key)) duplicate = true;
            target[key] = std::move(value);
        };
        if (parent.scope == Scope::root && (key == "tool" || key == "command" || key == "result" ||
                                           key == "ok" || key == "error")) {
            assign(metadata);
            if (key == "result") { rows.clear(); directories.clear(); row_error.clear(); }
        } else if (parent.scope == Scope::result && (key == "schema" || key == "algorithm" || key == "root" ||
                   key == "files" || key == "directories" || key == "file_count" || key == "directory_count" ||
                   key == "errors")) {
            assign(metadata["result"]);
            if (key == "files") { rows.clear(); row_error.clear(); }
            if (key == "directories") directories.clear();
        } else if (parent.scope == Scope::row && (key == "path" || key == "size" || key == "hash")) {
            assign(row);
        } else if (parent.scope == Scope::files && row_error.empty()) row_error = "清单 files 项不是对象";
        else if (parent.scope == Scope::errors) skipped = true;
        else if (parent.scope == Scope::directories) {
            if (!value.is_string()) bad_directory = true;
            else directories.push_back(value.get_ref<const std::string&>());
        }
    }
    bool null() override { scalar(nullptr); return true; }
    bool boolean(bool value) override { scalar(value); return true; }
    bool number_integer(number_integer_t value) override { scalar(value); return true; }
    bool number_unsigned(number_unsigned_t value) override { scalar(value); return true; }
    bool number_float(number_float_t value, const string_t&) override { scalar(value); return true; }
    bool string(string_t& value) override { scalar(std::move(value)); return true; }
    bool binary(binary_t&) override { scalar(Json::binary({})); return true; }
    bool start_object(std::size_t) override {
        Scope scope = Scope::ignored;
        if (frames.empty()) { metadata = Json::object(); scope = Scope::root; }
        else if (frames.back().scope == Scope::root && frames.back().key == "result") {
            scalar(Json::object()); scope = Scope::result;
        } else if (frames.back().scope == Scope::files) {
            row = Json::object(); scope = Scope::row;
        } else scalar(Json::object());
        frames.push_back({scope, {}}); return true;
    }
    bool key(string_t& key) override { frames.back().key = std::move(key); return true; }
    bool end_object() override {
        if (frames.back().scope == Scope::row && row_error.empty()) {
            if (!row.contains("path") || !row["path"].is_string()) row_error = "清单字段类型无效";
            else if (!core::is_json_manifest_relative_path(row["path"].get<std::string>())) row_error = "清单 path 不是非空相对路径";
            else if ((row.contains("size") && !row["size"].is_number_unsigned()) ||
                     !row.contains("hash") || !row["hash"].is_string() || row["hash"] == "")
                row_error = "清单文件缺少摘要或字段类型无效";
            else {
                const bool has_size = row.contains("size");
                if (!has_size) missing_size = true;
                rows.push_back({row["path"].get<std::string>(), row.value("size", std::uint64_t{0}),
                                row["hash"].get<std::string>(), has_size});
            }
        }
        frames.pop_back(); return true;
    }
    bool start_array(std::size_t) override {
        auto scope = Scope::ignored;
        if (!frames.empty() && frames.back().scope == Scope::result) {
            const auto& key = frames.back().key;
            if (key == "files") scope = Scope::files;
            if (key == "directories") scope = Scope::directories;
            if (key == "errors") scope = Scope::errors;
        }
        scalar(Json::array());
        frames.push_back({scope, {}}); return true;
    }
    bool end_array() override { frames.pop_back(); return true; }
    bool parse_error(std::size_t, const std::string&, const nlohmann::detail::exception& error) override {
        syntax_error = std::string("清单不是合法 JSON：") + error.what(); return false;
    }
};

// 严格路径使用清单写出的 / 分隔形式。这里只做字面检查，不能查询清单保存时的文件系统。
bool canonical_path(std::string_view path) {
    if (!core::is_json_manifest_relative_path(path) || path.ends_with('/') || path.find("//") != path.npos ||
        path == "." || path.starts_with("./") || path.ends_with("/.") || path.find("/./") != path.npos) return false;
#ifdef _WIN32
    if (path.find('\\') != path.npos) return false;
#endif
    return true;
}

bool valid_digest(std::string_view hex, core::Algorithm algorithm) {
    const auto expected = algorithm == core::Algorithm::Blake3 ? core::Algorithm::Sha256 : algorithm;
    return core::algorithm_from_hex_length(hex.size()) == expected &&
           hex.find_first_not_of("0123456789abcdefABCDEF") == hex.npos;
}

ParsedManifest validate(ManifestSax& sax, bool offline) {
    const auto fail = [](const std::string& message) { return ParsedManifest{false, "invalid_manifest", message, {}}; };
    const auto& doc = sax.metadata;
    if (!doc.is_object() || !doc.contains("tool") || doc["tool"] != "hashx" ||
        !doc.contains("command") || doc["command"] != "manifest" ||
        !doc.contains("result") || !doc["result"].is_object()) return fail("清单不是 hashx 生成的 JSON 目录清单");
    const auto& r = doc["result"];
    if (!r.contains("schema") || (r["schema"] != "hashx/manifest/v1" && r["schema"] != "hashx/manifest/v2")) {
        return fail("仅支持 hashx/manifest/v1 与 v2");
    }
    if (!sax.row_error.empty()) return fail(sax.row_error);
    if ((r.contains("algorithm") && !r["algorithm"].is_string()) ||
        (r.contains("root") && !r["root"].is_string()) ||
        (r.contains("files") && !r["files"].is_array())) return fail("清单字段类型无效");

    ParsedManifest parsed;
    auto& report = parsed.report;
    report.schema = r["schema"].get<std::string>();
    report.root = r.value("root", std::string{"."});
    const auto algorithm = core::parse_algorithm(r.value("algorithm", std::string{"sha256"}));
    if (!algorithm) return fail("不支持清单声明的算法");
    report.algorithm = core::algorithm_name(*algorithm);
    const bool structure = report.schema == structure_schema;
    const auto count_matches = [&](const char* key, std::size_t count) {
        return r.contains(key) && r[key].is_number_unsigned() && r[key].get<std::uint64_t>() == count;
    };
    // verify 也必须拒绝生产者已明确报告的部分失败，不能把缺少 files 当作空目录。
    if (sax.duplicate || sax.skipped || (doc.contains("ok") && doc["ok"] != true) ||
        (doc.contains("error") && !doc["error"].is_null()) || (r.contains("errors") && !r["errors"].is_array()) ||
        !r.contains("files") || report.root.empty() || report.root.find('\0') != report.root.npos ||
        (r.contains("file_count") && !count_matches("file_count", sax.rows.size()))) {
        return fail("清单含重复字段、失败项或缺失字段，或文件计数不符");
    }
    if (!structure && (r.contains("directories") || r.contains("directory_count"))) return fail("v1 不记录目录结构");
    if (offline || structure) {
        if (sax.missing_size || !r.contains("algorithm") || !r.contains("root")) return fail("清单缺少字段");
        if (structure) {
            if (sax.bad_directory || !r.contains("directories") || !r["directories"].is_array() ||
                !count_matches("directory_count", sax.directories.size())) return fail("目录条目或计数无效");
        }

        const auto valid_parent = [&](std::string_view path) {
            auto slash = path.rfind('/');
            if (slash == path.npos) return true;
            if (structure) return sax.directories.contains(path.substr(0, slash));
            while (slash != path.npos) {
                path = path.substr(0, slash);
                if (sax.rows.contains(path)) return false;
                slash = path.rfind('/');
            }
            return true;
        };
        sax.directories.sort_by_path();
        std::string previous;
        for (const auto& path : sax.directories) {
            if (!canonical_path(path) || path == previous || !valid_parent(path) || sax.rows.contains(path)) {
                return fail("目录路径非法、重复、缺少父目录或与文件冲突");
            }
            previous = path;
        }
        previous.clear();
        sax.rows.sort_by_path();
        for (const auto& file : sax.rows) {
            if (file.path == previous || !canonical_path(file.path) || !valid_parent(file.path) ||
                !valid_digest(file.hash, *algorithm)) return fail("文件路径非法、重复、父目录冲突或摘要无效");
            previous = file.path;
        }
        report.directories = std::move(sax.directories);
    }
    report.files = std::move(sax.rows);
    parsed.ok = true;
    return parsed;
}
}  // namespace

ParsedManifest parse_manifest_stream(std::istream& input, bool offline) {
    ManifestSax sax;
    bool parsed = false;
    try { parsed = Json::sax_parse(input, &sax); }
    catch (const std::ios_base::failure&) { return {false, "io_error", "读取清单失败", {}}; }
    if (input.bad()) return {false, "io_error", "读取清单失败", {}};
    if (!parsed) return {false, "invalid_manifest", sax.syntax_error, {}};
    return validate(sax, offline);
}

ParsedManifest parse_manifest_envelope(std::string_view json_text) {
    std::istringstream input{std::string(json_text)};
    return parse_manifest_stream(input);
}

}  // namespace hashx::output
