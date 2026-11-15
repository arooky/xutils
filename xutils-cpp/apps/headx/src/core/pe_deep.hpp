#pragma once

#include "output/model.hpp"

#include <cstddef>
#include <cstdint>
#include <istream>
#include <optional>
#include <span>
#include <string>
#include <vector>

namespace headx::core {

inline constexpr std::size_t kMaxPeSections = 1024;
inline constexpr std::size_t kMaxPeImports = 100000;

struct PeDeepList {
    std::vector<output::PeSection> sections;
    std::vector<std::string> imports;
    std::uint64_t extra_bytes_read = 0;
};

// 把 prefix 当作完整文件（stdin / 已读尽的小 PE）。
PeDeepList list_pe_deep(std::span<const unsigned char> whole);

// 可 seek 文件：按偏移读节表与导入描述符，不把节 raw 读进内存。
// already_read：嗅探前缀已计入 bytes_read 的字节数，只把超出部分记入 extra。
PeDeepList list_pe_deep(std::istream& in, std::uint64_t file_size, std::uint64_t already_read = 0);

inline constexpr std::size_t kMaxPeLinkName = 4096;
inline constexpr std::uint64_t kPeLinkNameBudget = 1024 * 1024;

struct PeLinksList {
    std::vector<std::optional<std::string>> delay_imports;
    std::optional<output::PeExports> exports;
    std::uint64_t extra_bytes_read = 0;
};

PeLinksList list_pe_links(std::span<const unsigned char> whole);
PeLinksList list_pe_links(std::istream& in, std::span<const unsigned char> prefix, std::uint64_t file_size);

}  // namespace headx::core
