#pragma once

#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace headx::cli {

struct GlobalOptions {
    bool json = false;
    bool quiet = false;
    bool no_color = false;
    bool preview = false;
    bool entries = false;
    bool diagnose = false;
    bool chunks = false;
    bool pe = false;
    bool sections = false;
    bool custom_names = false;
    bool load_commands = false;
    bool macho_links = false;
    bool pe_links = false;
    int verbose = 0;
    std::optional<std::string> files0_from;
    // 1–4096；未设置表示不预览原始前缀。
    std::optional<std::uint32_t> hex_bytes;
};

#ifdef _WIN32
std::vector<std::string> utf8_command_line();
#endif

}  // namespace headx::cli
