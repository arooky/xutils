#pragma once

#include "output/model.hpp"

#include <cstddef>
#include <cstdint>
#include <istream>
#include <span>
#include <vector>

namespace headx::core {

inline constexpr std::size_t kMaxMachoLoadCommands = 100000;
// 单条依赖名正文上限（不含 NUL）。名称扫描总预算 1 MiB，含 NUL 与失败扫描。
inline constexpr std::uint64_t kMaxMachoLinkName = 4096;
inline constexpr std::uint64_t kMachoLinkNameBudget = 1024ull * 1024ull;

struct MachoLoadCommandList {
    std::vector<output::MachoLoadCommand> commands;
    std::vector<output::MachoLink> links;
    std::uint64_t extra_bytes_read = 0;
};

// 调用方已确认 thin Mach-O 魔数。只在 whole 范围内收录完整命令。
// with_links 为真时，同一次遍历填写 links，不再二次扫描。
MachoLoadCommandList list_macho_load_commands(std::span<const unsigned char> whole, bool with_links = false);

// 可 seek 文件：头部取自 prefix，命令头超出 prefix 时 seek 读取 8 字节。
// with_links 时再按固定字段和有界名称做随机读取，不按 cmdsize 分配，seek 跨度不计入 extra。
// already_read：嗅探已计入 bytes_read 的字节数，只把超出部分记入 extra。
MachoLoadCommandList list_macho_load_commands(std::istream& in, std::span<const unsigned char> prefix,
                                              std::uint64_t file_size, std::uint64_t already_read,
                                              bool with_links = false);

}  // namespace headx::core
