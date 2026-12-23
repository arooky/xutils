#pragma once

#include <cstdint>
#include <istream>
#include <span>
#include <string>
#include <vector>

namespace headx::core {

inline constexpr std::uint64_t kMaxZipCdBytes = 16ull * 1024ull * 1024ull;
inline constexpr std::size_t kMaxZipEntries = 100000;

enum class ZipFinding {
    directory_read,
    empty_directory,
    end_not_found,
    short_read,
    directory_bounds,
    entry_record,
    entry_count,
    zip64_record,
    multi_disk,
    directory_extension,
    prefix_limit,
    directory_limit,
    entry_limit,
};

struct ZipEntryList {
    ZipFinding finding = ZipFinding::end_not_found;
    std::vector<std::string> names;
    std::uint64_t extra_bytes_read = 0;
};

// 把 prefix 当作完整文件（stdin / 已读尽的小归档）。
ZipEntryList list_zip_central_directory(std::span<const unsigned char> whole);

// 可 seek 文件：从末尾定位 EOCD，只读中央目录，不解压。
ZipEntryList list_zip_central_directory(std::istream& in, std::uint64_t file_size);

}  // namespace headx::core
