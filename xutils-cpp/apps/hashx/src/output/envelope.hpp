#pragma once

#include "model.hpp"

#include <ostream>
#include <string>
#include <string_view>

namespace hashx::output {

void write_error_envelope(std::ostream& out, std::string_view command, std::string_view code,
                          std::string_view message);

void write_hash(std::ostream& out, std::ostream& err, const HashReport& report, const RenderOptions& opts);
void write_compare(std::ostream& out, std::ostream& err, const CompareReport& report, const RenderOptions& opts);
void write_manifest(std::ostream& out, std::ostream& err, const ManifestReport& report, const RenderOptions& opts);
void write_verify(std::ostream& out, std::ostream& err, const VerifyReport& report, const RenderOptions& opts);
void write_duplicates(std::ostream& out, std::ostream& err, const DuplicatesReport& report, const RenderOptions& opts);
void write_diff(std::ostream& out, std::ostream& err, const DiffReport& report, const RenderOptions& opts);

// 解析 hashx manifest --json envelope；失败时 error 非空。
struct ParsedManifest {
    bool ok = false;
    std::string error_code;
    std::string error_message;
    ManifestReport report;
};

ParsedManifest parse_manifest_envelope(std::string_view json_text);
ParsedManifest parse_manifest_stream(std::istream& input, bool offline = false);

}  // namespace hashx::output
