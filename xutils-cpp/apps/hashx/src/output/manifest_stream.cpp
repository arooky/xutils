#include "envelope.hpp"
#include "core/fsx.hpp"
#include <nlohmann/json.hpp>
#include <istream>
#include <vector>

namespace hashx::output {
namespace {
using Json = nlohmann::json;
struct ManifestSax final : nlohmann::json_sax<Json> {
    enum class Scope { root, result, files, row, ignored };
    struct Frame { Scope scope; std::string key; };
    std::vector<Frame> frames;
    Json metadata, row;
    core::DiskRows<ManifestFileJson> rows;
    std::string row_error, syntax_error;

    void scalar(Json value) {
        if (frames.empty()) { metadata = std::move(value); return; }
        auto& parent = frames.back();
        if (parent.scope == Scope::root && (parent.key == "tool" || parent.key == "command" || parent.key == "result")) {
            metadata[parent.key] = std::move(value);
            if (parent.key == "result") { rows.clear(); row_error.clear(); }
        } else if (parent.scope == Scope::result &&
                   (parent.key == "schema" || parent.key == "algorithm" || parent.key == "root" || parent.key == "files")) {
            metadata["result"][parent.key] = std::move(value);
            if (parent.key == "files") { rows.clear(); row_error.clear(); }
        } else if (parent.scope == Scope::row && (parent.key == "path" || parent.key == "size" || parent.key == "hash")) {
            row[parent.key] = std::move(value);
        } else if (parent.scope == Scope::files && row_error.empty()) row_error = "清单 files 项不是对象";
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
                     (row.contains("hash") && !row["hash"].is_string())) row_error = "清单字段类型无效";
            else rows.push_back({row["path"].get<std::string>(), row.value("size", std::uint64_t{0}), row.value("hash", std::string{})});
        }
        frames.pop_back(); return true;
    }
    bool start_array(std::size_t) override {
        const bool files = !frames.empty() && frames.back().scope == Scope::result && frames.back().key == "files";
        scalar(Json::array());
        frames.push_back({files ? Scope::files : Scope::ignored, {}}); return true;
    }
    bool end_array() override { frames.pop_back(); return true; }
    bool parse_error(std::size_t, const std::string&, const nlohmann::detail::exception& error) override {
        syntax_error = std::string("清单不是合法 JSON：") + error.what(); return false;
    }
};
}

ParsedManifest parse_manifest_stream(std::istream& input) {
    ManifestSax sax;
    bool parsed = false;
    try { parsed = Json::sax_parse(input, &sax); }
    catch (const std::ios_base::failure&) { return {false, "io_error", "读取清单失败", {}}; }
    if (input.bad()) return {false, "io_error", "读取清单失败", {}};
    if (!parsed) return {false, "invalid_manifest", sax.syntax_error, {}};
    // 仅小型头信息走既有校验器，逐项数据始终在有界缓存的磁盘工作区中。
    auto header = parse_manifest_envelope(sax.metadata.dump());
    if (!header.ok) return header;
    if (!sax.row_error.empty()) return {false, "invalid_manifest", sax.row_error, {}};
    header.report.files = std::move(sax.rows);
    return header;
}
}
