#pragma once

#include "output/model.hpp"

#include <cstdint>
#include <istream>
#include <span>
#include <vector>

namespace headx::core {

inline constexpr std::size_t kMaxPngChunks = 100000;

struct PngChunkList {
    std::vector<output::PngChunk> chunks;
    std::uint64_t extra_bytes_read = 0;
};

// 把 prefix 当作完整文件（stdin / 已读尽的小 PNG）。
PngChunkList list_png_chunks(std::span<const unsigned char> whole);

// 可 seek 文件：读 chunk 头后 skip payload+CRC，不把 data 读进内存。
// already_read：嗅探前缀已计入 bytes_read 的字节数，只把超出部分记入 extra。
PngChunkList list_png_chunks(std::istream& in, std::uint64_t file_size, std::uint64_t already_read = 0);

}  // namespace headx::core
