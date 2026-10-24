#pragma once

#include "output/model.hpp"

#include <cstdint>
#include <istream>
#include <span>
#include <vector>

namespace headx::core {

inline constexpr std::size_t kMaxWasmSections = 100000;
inline constexpr std::uint32_t kMaxWasmCustomNameBytes = 4096;
inline constexpr std::uint64_t kMaxWasmCustomNameBudget = 1024ull * 1024ull;

struct WasmSectionList {
    std::vector<output::WasmSection> sections;
    std::uint64_t extra_bytes_read = 0;
};

// 从偏移 8 起扫描。调用方已确认 version=1。
// custom_names 为假时只记录 id / offset / size，不读 payload。
// 为真时仅 id=0 读取 payload 开头的名称，仍不按不可信长度分配，并跳过其余 payload。
WasmSectionList list_wasm_sections(std::span<const unsigned char> whole, bool custom_names = false);

// 可 seek 文件：读完 id 与 LEB128 后按文件大小跳过 payload。
// already_read：嗅探前缀已计入 bytes_read 的字节数，只把超出部分记入 extra。
// 实际读到的名称字节同样计入 extra；被跳过的剩余 payload 不计入。
WasmSectionList list_wasm_sections(std::istream& in, std::uint64_t file_size, std::uint64_t already_read = 0,
                                   bool custom_names = false);

}  // namespace headx::core
