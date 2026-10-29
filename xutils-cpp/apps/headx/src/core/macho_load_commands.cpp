#include "macho_load_commands.hpp"

#include <algorithm>
#include <limits>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace headx::core {
namespace {

constexpr std::uint64_t kCmdHeader = 8;

// mach-o/loader.h。LC_REQ_DYLD 已含在官方常量里，不把普通命令再或上高位当成同一种。
constexpr std::uint32_t kLcLoadDylib = 0x0000000cu;
constexpr std::uint32_t kLcIdDylib = 0x0000000du;
constexpr std::uint32_t kLcLoadWeakDylib = 0x80000018u;
constexpr std::uint32_t kLcRpath = 0x8000001cu;
constexpr std::uint32_t kLcReexportDylib = 0x8000001fu;
constexpr std::uint32_t kLcLazyLoadDylib = 0x00000020u;
constexpr std::uint32_t kLcLoadUpwardDylib = 0x80000023u;

constexpr std::uint32_t kDylibFixed = 24;
constexpr std::uint32_t kRpathFixed = 12;

struct ThinHeader {
    bool little = false;
    bool bits64 = false;
    std::uint32_t ncmds = 0;
    std::uint32_t sizeofcmds = 0;
};

struct LinkKind {
    const char* kind = "";
    std::uint32_t fixed = 0;
    bool dylib = false;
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

// 严格 UTF-8：拒绝超长编码、代理项、超过 U+10FFFF 的码点与截断序列。空串合法。
// 不把非法字节换成 U+FFFD。
bool strict_utf8(std::string_view s) {
    const auto* p = reinterpret_cast<const unsigned char*>(s.data());
    const auto* end = p + s.size();
    while (p < end) {
        const unsigned char c = *p;
        if (c <= 0x7F) {
            ++p;
            continue;
        }
        int need = 0;
        unsigned char lo = 0x80;
        unsigned char hi = 0xBF;
        if (c >= 0xC2 && c <= 0xDF) {
            need = 1;
        } else if (c == 0xE0) {
            need = 2;
            lo = 0xA0;
        } else if ((c >= 0xE1 && c <= 0xEC) || (c >= 0xEE && c <= 0xEF)) {
            need = 2;
        } else if (c == 0xED) {
            need = 2;
            hi = 0x9F;
        } else if (c == 0xF0) {
            need = 3;
            lo = 0x90;
        } else if (c >= 0xF1 && c <= 0xF3) {
            need = 3;
        } else if (c == 0xF4) {
            need = 3;
            hi = 0x8F;
        } else {
            return false;
        }
        if (end - p < static_cast<std::ptrdiff_t>(need) + 1) {
            return false;
        }
        for (int i = 1; i <= need; ++i) {
            const unsigned char cc = p[i];
            const unsigned char min_b = i == 1 ? lo : static_cast<unsigned char>(0x80);
            const unsigned char max_b = i == 1 ? hi : static_cast<unsigned char>(0xBF);
            if (cc < min_b || cc > max_b) {
                return false;
            }
        }
        p += static_cast<std::size_t>(need) + 1;
    }
    return true;
}

std::optional<LinkKind> link_kind(std::uint32_t cmd) {
    switch (cmd) {
        case kLcLoadDylib:
            return LinkKind{"load", kDylibFixed, true};
        case kLcIdDylib:
            return LinkKind{"id", kDylibFixed, true};
        case kLcLoadWeakDylib:
            return LinkKind{"weak", kDylibFixed, true};
        case kLcReexportDylib:
            return LinkKind{"reexport", kDylibFixed, true};
        case kLcLazyLoadDylib:
            return LinkKind{"lazy", kDylibFixed, true};
        case kLcLoadUpwardDylib:
            return LinkKind{"upward", kDylibFixed, true};
        case kLcRpath:
            return LinkKind{"rpath", kRpathFixed, false};
        default:
            return std::nullopt;
    }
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

// 读 [off, off+n)。完全落在 prefix 内则直接拷贝，不增加 extra。
// 否则 seek 后只读这 n 字节；extra 只加偏移 >= already_read 的实际读到字节，不含 seek 跨度。
// 返回实际得到的字节数。流失败时已读到的部分仍计入 extra。
template <typename ReadRaw>
std::uint64_t read_window(std::uint64_t off, unsigned char* dest, std::uint64_t n, std::uint64_t already_read,
                          std::uint64_t& extra, ReadRaw&& read_raw) {
    if (n == 0) {
        return 0;
    }
    const auto got = read_raw(off, dest, n);
    if (got == 0) {
        return 0;
    }
    const std::uint64_t lo = std::max(off, already_read);
    const std::uint64_t hi = off + got;
    if (hi > lo) {
        extra += hi - lo;
    }
    return got;
}

template <typename ReadRaw>
void fill_link(output::MachoLink& link, const LinkKind& kind, bool little, std::uint64_t pos, std::uint32_t cmdsize,
               std::uint64_t already_read, std::uint64_t& extra, std::uint64_t& budget, ReadRaw&& read_raw) {
    const auto size64 = static_cast<std::uint64_t>(cmdsize);
    if (size64 < kind.fixed) {
        return;
    }
    const std::uint64_t tail = kind.fixed - kCmdHeader;
    unsigned char fixed[16]{};
    if (pos > std::numeric_limits<std::uint64_t>::max() - kCmdHeader) {
        return;
    }
    const auto fixed_got = read_window(pos + kCmdHeader, fixed, tail, already_read, extra, read_raw);
    if (fixed_got != tail) {
        return;
    }
    const std::uint32_t str_off = u32_at(fixed, little);
    if (kind.dylib) {
        link.timestamp = u32_at(fixed + 4, little);
        link.current_version = u32_at(fixed + 8, little);
        link.compatibility_version = u32_at(fixed + 12, little);
    }
    // 字符串偏移相对本命令起点，必须落在固定结构之后的 payload 内。
    if (str_off < kind.fixed || static_cast<std::uint64_t>(str_off) >= size64 ||
        pos > std::numeric_limits<std::uint64_t>::max() - str_off) {
        return;
    }
    if (budget == 0) {
        return;
    }
    const std::uint64_t room = size64 - str_off;
    const std::uint64_t cap = std::min(room, std::min(kMaxMachoLinkName + 1, budget));
    if (cap == 0) {
        return;
    }
    std::vector<unsigned char> window(static_cast<std::size_t>(cap));
    const auto got = read_window(pos + str_off, window.data(), cap, already_read, extra, read_raw);
    budget -= got;
    if (got == 0) {
        return;
    }
    const auto nul = std::find(window.begin(), window.begin() + static_cast<std::ptrdiff_t>(got), 0);
    if (nul == window.begin() + static_cast<std::ptrdiff_t>(got)) {
        return;
    }
    const auto len = static_cast<std::size_t>(nul - window.begin());
    if (len > kMaxMachoLinkName) {
        return;
    }
    std::string name(reinterpret_cast<const char*>(window.data()), len);
    if (!strict_utf8(name)) {
        return;
    }
    link.name = std::move(name);
}

// available_end：可确认存在的字节终点（文件大小或 stdin 前缀长度）。
// 命令头损坏、越界、错对齐或超出可用范围时停止，不列入该项。
// 链接元数据损坏时仍保留该项（字段为 null）并按已验证的 cmdsize 继续。
template <typename ReadCmdHeader, typename ReadRaw>
MachoLoadCommandList walk(const ThinHeader& h, std::uint64_t available_end, bool with_links,
                          std::uint64_t already_read, ReadCmdHeader&& read_cmd_header, ReadRaw&& read_raw) {
    MachoLoadCommandList out;
    const std::uint64_t start = header_size(h);
    const std::uint64_t align = h.bits64 ? 8 : 4;
    const std::uint64_t declared_end = start + static_cast<std::uint64_t>(h.sizeofcmds);
    const std::uint64_t end = std::min(declared_end, available_end);
    std::uint64_t budget = kMachoLinkNameBudget;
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
        if (with_links) {
            if (const auto kind = link_kind(cmd)) {
                output::MachoLink link;
                link.cmd = cmd;
                link.offset = pos;
                link.size = cmdsize;
                link.kind = kind->kind;
                fill_link(link, *kind, h.little, pos, cmdsize, already_read, out.extra_bytes_read, budget, read_raw);
                out.links.push_back(std::move(link));
            }
        }
        pos += size64;
    }
    return out;
}

}  // namespace

MachoLoadCommandList list_macho_load_commands(std::span<const unsigned char> whole, bool with_links) {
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
    auto read_raw = [&](std::uint64_t off, unsigned char* dest, std::uint64_t n) -> std::uint64_t {
        if (n == 0 || off > whole.size() || whole.size() - off < 1) {
            return 0;
        }
        const auto avail = static_cast<std::uint64_t>(whole.size() - static_cast<std::size_t>(off));
        const auto take = std::min(n, avail);
        std::copy_n(whole.data() + static_cast<std::size_t>(off), static_cast<std::size_t>(take), dest);
        return take;
    };
    // 整段已在缓冲里，already_read 取缓冲长度，extra 保持 0。
    return walk(*h, static_cast<std::uint64_t>(whole.size()), with_links, whole.size(), read_cmd_header, read_raw);
}

MachoLoadCommandList list_macho_load_commands(std::istream& in, std::span<const unsigned char> prefix,
                                              std::uint64_t file_size, std::uint64_t already_read, bool with_links) {
    const auto h = read_thin_header(prefix);
    if (!h) {
        return {};
    }
    const auto max_off = static_cast<std::uint64_t>(std::numeric_limits<std::streamoff>::max());
    auto read_cmd_header = [&](std::uint64_t off, std::uint32_t& cmd, std::uint32_t& cmdsize, std::uint64_t& extra) {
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
    auto read_raw = [&](std::uint64_t off, unsigned char* dest, std::uint64_t n) -> std::uint64_t {
        if (n == 0) {
            return 0;
        }
        if (off <= prefix.size() && prefix.size() - off >= n) {
            std::copy_n(prefix.data() + static_cast<std::size_t>(off), static_cast<std::size_t>(n), dest);
            return n;
        }
        if (off > max_off || max_off - off < n) {
            return 0;
        }
        in.clear();
        in.seekg(static_cast<std::streamoff>(off), std::ios::beg);
        if (!in) {
            return 0;
        }
        in.read(reinterpret_cast<char*>(dest), static_cast<std::streamsize>(n));
        return static_cast<std::uint64_t>(in.gcount());
    };
    return walk(*h, file_size, with_links, already_read, read_cmd_header, read_raw);
}

}  // namespace headx::core
