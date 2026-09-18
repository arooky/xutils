#pragma once

#include "core/encoding.hpp"
#include "core/exit_codes.hpp"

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
};

struct RenderOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    int verbose = 0;
};

}  // namespace encx::output
