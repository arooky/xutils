#pragma once

#include "output/model.hpp"

#include <cstddef>
#include <cstdint>
#include <iosfwd>
#include <istream>
#include <optional>
#include <span>
#include <string>
#include <string_view>

namespace headx::core {

inline constexpr std::size_t kPrefixLimit = 64 * 1024;

struct InspectFlags {
    bool list_zip_entries = false;
    bool diagnose_zip = false;
    bool list_png_chunks = false;
    bool list_pe_deep = false;
    bool list_wasm_sections = false;
    bool wasm_custom_names = false;
    bool list_macho_load_commands = false;
    bool list_macho_links = false;
    bool list_pe_links = false;
    // 1–4096；未设置表示不预览原始前缀。不触发额外读取。
    std::optional<std::uint32_t> hex_bytes;
    bool preview = false;
};

// 仅依据已读前缀判定（PE 若 e_lfanew 超出缓冲则不会报 pe）。
output::FileReport sniff_prefix(std::string_view path, std::span<const unsigned char> prefix,
                                std::optional<std::uint64_t> total_size,
                                std::optional<std::string> modified, bool preview = false);

// 从已打开的二进制流识别。file_size 为磁盘大小；stdin 传 nullopt。
output::FileReport inspect_stream(std::istream& in, std::string_view path,
                                  std::optional<std::uint64_t> file_size,
                                  std::optional<std::string> modified, bool can_seek,
                                  InspectFlags flags = {});

output::FileReport inspect_path_file(std::string_view utf8_path, InspectFlags flags = {});

}  // namespace headx::core
