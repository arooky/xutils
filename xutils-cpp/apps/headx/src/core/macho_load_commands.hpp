#pragma once

#include "output/model.hpp"

#include <cstddef>
#include <cstdint>
#include <istream>
#include <span>
#include <vector>

namespace headx::core {

inline constexpr std::size_t kMaxMachoLoadCommands = 100000;

struct MachoLoadCommandList {
    std::vector<output::MachoLoadCommand> commands;
    std::uint64_t extra_bytes_read = 0;
};

// 调用方已确认 thin Mach-O 魔数。只在 whole 范围内收录完整命令。
MachoLoadCommandList list_macho_load_commands(std::span<const unsigned char> whole);

// 可 seek 文件：头部取自 prefix，命令头超出 prefix 时 seek 读取 8 字节，载荷一律跳过。
// already_read：嗅探已计入 bytes_read 的字节数，只把超出部分记入 extra。
MachoLoadCommandList list_macho_load_commands(std::istream& in, std::span<const unsigned char> prefix,
                                              std::uint64_t file_size, std::uint64_t already_read);

}  // namespace headx::core
