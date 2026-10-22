#pragma once

#include "output/model.hpp"

#include <cstdint>
#include <istream>
#include <span>
#include <vector>

namespace headx::core {

inline constexpr std::size_t kMaxWasmSections = 100000;

struct WasmSectionList {
    std::vector<output::WasmSection> sections;
    std::uint64_t extra_bytes_read = 0;
};

// 从偏移 8 起扫描。调用方已确认 version=1。
// 只记录 id / offset / size，不读 payload，也不按声明长度分配内存。
WasmSectionList list_wasm_sections(std::span<const unsigned char> whole);

// 可 seek 文件：读完 id 与 LEB128 后按文件大小跳过 payload。
// already_read：嗅探前缀已计入 bytes_read 的字节数，只把超出部分记入 extra。
WasmSectionList list_wasm_sections(std::istream& in, std::uint64_t file_size, std::uint64_t already_read = 0);

}  // namespace headx::core
