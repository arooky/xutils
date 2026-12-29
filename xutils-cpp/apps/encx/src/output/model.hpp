#pragma once

#include "core/encoding.hpp"
#include "core/exit_codes.hpp"

#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace encx::output {

struct ErrorInfo {
    std::string code;
    std::string message;
};

struct FileReport {
    std::string path;
    bool ok = true;
    std::optional<std::string> encoding;
    std::optional<core::EncodingBasis> encoding_basis;
    std::string newline = "none";
    std::optional<std::string> bom;
    bool binary = false;
    bool valid_utf8 = false;
    std::optional<std::uint64_t> size;
    std::optional<std::string> encoding_from;
    std::optional<std::string> encoding_to;
    std::optional<std::string> newline_from;
    std::optional<std::string> newline_to;
    bool changed = false;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
    bool report_controls = false;
    bool has_control_characters = false;
    std::uint64_t control_character_count = 0;
};

struct Report {
    std::string command;
    std::vector<FileReport> files;
    std::optional<ErrorInfo> error;
    int exit_code = 0;
    bool dry_run = false;
    std::optional<std::string> not_encoding;
    int match_count = 0;
    std::optional<std::vector<std::string>> exclude;
    // convert/newline 的 stdin 过滤器：人类轨非 dry-run 时 stdout 只放这些字节
    bool emit_filter_stdout = false;
    std::vector<std::byte> filter_stdout;
};

struct RenderOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
};

}  // namespace encx::output
