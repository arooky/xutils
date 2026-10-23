#include "macho_load_commands.hpp"

#include <algorithm>
#include <limits>
#include <optional>

namespace headx::core {
namespace {

constexpr std::uint64_t kCmdHeader = 8;

struct ThinHeader {
    bool little = false;
    bool bits64 = false;
    std::uint32_t ncmds = 0;
    std::uint32_t sizeofcmds = 0;
};

std::uint32_t u32_at(const unsigned char* p, bool little) {
    if (little) {
        return static_cast<std::uint32_t>(p[0]) | (static_cast<std::uint32_t>(p[1]) << 8) |
               (static_cast<std::uint32_t>(p[2]) << 16) | (static_cast<std::uint32_t>(p[3]) << 24);
    }
    return (static_cast<std::uint32_t>(p[0]) << 24) | (static_cast<std::uint32_t>(p[1]) << 16) |
           (static_cast<std::uint32_t>(p[2]) << 8) | static_cast<std::uint32_t>(p[3]);
}

std::uint64_t header_size(const ThinHeader& h) {
    return h.bits64 ? 32 : 28;
}

// 只接受 thin 魔数；fat 与其它返回空。头不完整（32 位 28 字节、64 位 32 字节）同样返回空。
std::optional<ThinHeader> read_thin_header(std::span<const unsigned char> b) {
    if (b.size() < 4) {
        return std::nullopt;
    }
    ThinHeader h;
    const unsigned char m0 = b[0];
    const unsigned char m1 = b[1];
    const unsigned char m2 = b[2];
    const unsigned char m3 = b[3];
    if (m0 == 0xce && m1 == 0xfa && m2 == 0xed && m3 == 0xfe) {
        h.little = true;
    } else if (m0 == 0xfe && m1 == 0xed && m2 == 0xfa && m3 == 0xce) {
        h.little = false;
    } else if (m0 == 0xcf && m1 == 0xfa && m2 == 0xed && m3 == 0xfe) {
        h.little = true;
        h.bits64 = true;
    } else if (m0 == 0xfe && m1 == 0xed && m2 == 0xfa && m3 == 0xcf) {
        h.bits64 = true;
    } else {
        return std::nullopt;
    }
    if (b.size() < header_size(h)) {
        return std::nullopt;
    }
    h.ncmds = u32_at(b.data() + 16, h.little);
    h.sizeofcmds = u32_at(b.data() + 20, h.little);
    return h;
}

// available_end：可确认存在的字节终点（文件大小或 stdin 前缀长度）。
// 每条命令须在声明范围与可用范围内完整，否则停止并保留此前项。
template <typename ReadCmdHeader>
MachoLoadCommandList walk(const ThinHeader& h, std::uint64_t available_end, ReadCmdHeader&& read_cmd_header) {
    MachoLoadCommandList out;
    const std::uint64_t start = header_size(h);
    const std::uint64_t align = h.bits64 ? 8 : 4;
    const std::uint64_t declared_end = start + static_cast<std::uint64_t>(h.sizeofcmds);
    const std::uint64_t end = std::min(declared_end, available_end);
    std::uint64_t pos = start;
    for (std::uint32_t i = 0; i < h.ncmds && out.commands.size() < kMaxMachoLoadCommands; ++i) {
        if (pos > end || end - pos < kCmdHeader) {
            break;
        }
        std::uint32_t cmd = 0;
        std::uint32_t cmdsize = 0;
        if (!read_cmd_header(pos, cmd, cmdsize, out.extra_bytes_read)) {
            break;
        }
        const auto size64 = static_cast<std::uint64_t>(cmdsize);
        if (size64 < kCmdHeader || size64 % align != 0 || size64 > end - pos) {
            break;
        }
        out.commands.push_back(output::MachoLoadCommand{cmd, pos, cmdsize});
        pos += size64;
    }
    return out;
}

}  // namespace

MachoLoadCommandList list_macho_load_commands(std::span<const unsigned char> whole) {
    const auto h = read_thin_header(whole);
    if (!h) {
        return {};
    }
    auto read_cmd_header = [&](std::uint64_t off, std::uint32_t& cmd, std::uint32_t& cmdsize, std::uint64_t&) {
        if (off > whole.size() || whole.size() - off < kCmdHeader) {
            return false;
        }
        const unsigned char* p = whole.data() + static_cast<std::size_t>(off);
        cmd = u32_at(p, h->little);
        cmdsize = u32_at(p + 4, h->little);
        return true;
    };
    return walk(*h, static_cast<std::uint64_t>(whole.size()), read_cmd_header);
}

MachoLoadCommandList list_macho_load_commands(std::istream& in, std::span<const unsigned char> prefix,
                                              std::uint64_t file_size, std::uint64_t already_read) {
    const auto h = read_thin_header(prefix);
    if (!h) {
        return {};
    }
    const auto max_off = static_cast<std::uint64_t>(std::numeric_limits<std::streamoff>::max());
    auto read_cmd_header = [&](std::uint64_t off, std::uint32_t& cmd, std::uint32_t& cmdsize,
                               std::uint64_t& extra) {
        unsigned char buf[kCmdHeader]{};
        if (off <= prefix.size() && prefix.size() - off >= kCmdHeader) {
            std::copy_n(prefix.data() + static_cast<std::size_t>(off), kCmdHeader, buf);
        } else {
            if (off > max_off || max_off - off < kCmdHeader) {
                return false;
            }
            in.clear();
            in.seekg(static_cast<std::streamoff>(off), std::ios::beg);
            if (!in) {
                return false;
            }
            in.read(reinterpret_cast<char*>(buf), static_cast<std::streamsize>(kCmdHeader));
            const auto got = static_cast<std::uint64_t>(in.gcount());
            const std::uint64_t lo = std::max(off, already_read);
            const std::uint64_t hi = off + got;
            if (hi > lo) {
                extra += hi - lo;
            }
            if (got != kCmdHeader) {
                return false;
            }
        }
        cmd = u32_at(buf, h->little);
        cmdsize = u32_at(buf + 4, h->little);
        return true;
    };
    return walk(*h, file_size, read_cmd_header);
}

}  // namespace headx::core
