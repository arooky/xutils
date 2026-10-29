#include "core/macho_load_commands.hpp"
#include "core/sniff.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdint>
#include <span>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

using headx::core::inspect_stream;
using headx::core::kMaxMachoLoadCommands;
using headx::core::kPrefixLimit;
using headx::core::list_macho_load_commands;

namespace {

struct Layout {
    bool bits64 = false;
    bool little = true;
};

void put32(std::vector<unsigned char>& b, std::size_t at, std::uint32_t v, bool little) {
    if (b.size() < at + 4) {
        b.resize(at + 4, 0);
    }
    for (int i = 0; i < 4; ++i) {
        const int shift = little ? i * 8 : (3 - i) * 8;
        b[at + static_cast<std::size_t>(i)] = static_cast<unsigned char>((v >> shift) & 0xFFu);
    }
}

// 合成 thin Mach-O 头：magic + cputype + cpusubtype + filetype + ncmds + sizeofcmds + flags (+ reserved)。
std::vector<unsigned char> thin_header(Layout l, std::uint32_t ncmds, std::uint32_t sizeofcmds) {
    std::vector<unsigned char> b(l.bits64 ? 32 : 28, 0);
    const std::uint32_t magic = l.bits64 ? 0xfeedfacfu : 0xfeedfaceu;
    put32(b, 0, magic, l.little);
    put32(b, 4, l.bits64 ? 0x0100000cu : 7u, l.little);
    put32(b, 12, 2, l.little);
    put32(b, 16, ncmds, l.little);
    put32(b, 20, sizeofcmds, l.little);
    return b;
}

void append_cmd(std::vector<unsigned char>& b, Layout l, std::uint32_t cmd, std::uint32_t cmdsize,
                unsigned char fill = 0xEE) {
    const std::size_t at = b.size();
    b.resize(at + cmdsize, fill);
    put32(b, at, cmd, l.little);
    put32(b, at + 4, cmdsize, l.little);
}

std::stringstream as_stream(const std::vector<unsigned char>& bytes) {
    return std::stringstream(std::string(reinterpret_cast<const char*>(bytes.data()), bytes.size()),
                             std::ios::in | std::ios::binary);
}

headx::core::InspectFlags lc_flags() {
    headx::core::InspectFlags f;
    f.list_macho_load_commands = true;
    return f;
}

}  // namespace

TEST_CASE("四种 thin 变体均按端序列出 cmd/offset/size") {
    const Layout variants[] = {{false, true}, {false, false}, {true, true}, {true, false}};
    for (const auto l : variants) {
        CAPTURE(l.bits64);
        CAPTURE(l.little);
        const std::uint32_t s1 = l.bits64 ? 24 : 20;
        const std::uint32_t s2 = 16;
        auto b = thin_header(l, 2, s1 + s2);
        append_cmd(b, l, l.bits64 ? 0x19u : 0x1u, s1);
        append_cmd(b, l, 0x80000022u, s2);
        const std::uint64_t hdr = l.bits64 ? 32 : 28;

        const auto listed = list_macho_load_commands(b);
        REQUIRE(listed.commands.size() == 2);
        CHECK(listed.commands[0].cmd == (l.bits64 ? 0x19u : 0x1u));
        CHECK(listed.commands[0].offset == hdr);
        CHECK(listed.commands[0].size == s1);
        CHECK(listed.commands[1].cmd == 0x80000022u);
        CHECK(listed.commands[1].offset == hdr + s1);
        CHECK(listed.commands[1].size == s2);
        CHECK(listed.extra_bytes_read == 0);

        auto in = as_stream(b);
        const auto report = inspect_stream(in, "thin", b.size(), std::nullopt, true, lc_flags());
        CHECK(report.exit_code == 0);
        CHECK(report.kind == "macho");
        REQUIRE(report.macho);
        CHECK(report.macho->bits == (l.bits64 ? "64" : "32"));
        CHECK(report.macho->endian == (l.little ? "le" : "be"));
        REQUIRE(report.macho->load_commands);
        CHECK(report.macho->load_commands->size() == 2);
        CHECK(report.bytes_read == b.size());
    }
}

TEST_CASE("0 条命令得到空数组") {
    const Layout l{true, true};
    const auto b = thin_header(l, 0, 0);
    CHECK(list_macho_load_commands(b).commands.empty());
    auto in = as_stream(b);
    const auto report = inspect_stream(in, "empty", b.size(), std::nullopt, true, lc_flags());
    REQUIRE(report.macho);
    REQUIRE(report.macho->load_commands);
    CHECK(report.macho->load_commands->empty());
}

TEST_CASE("未知 cmd 与高位标志保留完整无符号值") {
    const Layout l{true, false};
    auto b = thin_header(l, 3, 24);
    append_cmd(b, l, 0xFFFFFFFFu, 8);
    append_cmd(b, l, 0x80000028u, 8);
    append_cmd(b, l, 0x12345678u, 8);
    const auto listed = list_macho_load_commands(b);
    REQUIRE(listed.commands.size() == 3);
    CHECK(listed.commands[0].cmd == 0xFFFFFFFFu);
    CHECK(listed.commands[1].cmd == 0x80000028u);
    CHECK(listed.commands[2].cmd == 0x12345678u);
}

TEST_CASE("fat 输出空数组且不进入切片") {
    std::vector<unsigned char> b{0xca, 0xfe, 0xba, 0xbe, 0, 0, 0, 2};
    b.resize(64, 0);
    // 切片内放一个看起来像 thin 的头，确保不会被解析。
    const auto inner = thin_header({true, true}, 1, 8);
    std::copy(inner.begin(), inner.end(), b.begin() + 8);
    CHECK(list_macho_load_commands(b).commands.empty());
    auto in = as_stream(b);
    const auto report = inspect_stream(in, "fat", b.size(), std::nullopt, true, lc_flags());
    CHECK(report.exit_code == 0);
    CHECK(report.kind == "macho");
    REQUIRE(report.macho);
    CHECK(report.macho->fat);
    REQUIRE(report.macho->load_commands);
    CHECK(report.macho->load_commands->empty());
    CHECK(report.bytes_read == b.size());
}

TEST_CASE("Java class (CAFEBABE + 大 nfat) 不是 macho，忽略 --load-commands") {
    const std::vector<unsigned char> b{0xca, 0xfe, 0xba, 0xbe, 0x00, 0x00, 0x00, 0x34, 0x00, 0x10};
    auto in = as_stream(b);
    const auto report = inspect_stream(in, "A.class", b.size(), std::nullopt, true, lc_flags());
    CHECK(report.exit_code == 0);
    CHECK(report.kind != "macho");
    CHECK_FALSE(report.macho);
}

TEST_CASE("短头：magic 匹配但头不足时为空数组") {
    for (const bool bits64 : {false, true}) {
        CAPTURE(bits64);
        auto b = thin_header({bits64, true}, 1, 8);
        b.pop_back();
        CHECK(list_macho_load_commands(b).commands.empty());
        auto in = as_stream(b);
        const auto report = inspect_stream(in, "short", b.size(), std::nullopt, true, lc_flags());
        CHECK(report.exit_code == 0);
        CHECK(report.kind == "macho");
        REQUIRE(report.macho);
        REQUIRE(report.macho->load_commands);
        CHECK(report.macho->load_commands->empty());
    }
}

TEST_CASE("cmdsize 小于 8 时停止并保留此前项") {
    const Layout l{false, true};
    auto b = thin_header(l, 2, 16);
    append_cmd(b, l, 1, 8);
    const std::size_t at = b.size();
    b.resize(at + 8, 0);
    put32(b, at, 2, l.little);
    put32(b, at + 4, 4, l.little);
    const auto listed = list_macho_load_commands(b);
    REQUIRE(listed.commands.size() == 1);
    CHECK(listed.commands[0].cmd == 1);
}

TEST_CASE("错对齐：32 位须 4 对齐、64 位须 8 对齐") {
    {
        const Layout l{false, true};
        auto b = thin_header(l, 2, 8 + 12);
        append_cmd(b, l, 1, 8);
        b.resize(b.size() + 12, 0);
        put32(b, 36, 2, l.little);
        put32(b, 40, 10, l.little);
        const auto listed = list_macho_load_commands(b);
        REQUIRE(listed.commands.size() == 1);
    }
    {
        const Layout l{true, true};
        auto b = thin_header(l, 2, 12 + 8);
        append_cmd(b, l, 1, 12);
        append_cmd(b, l, 2, 8);
        CHECK(list_macho_load_commands(b).commands.empty());

        auto ok = thin_header(l, 1, 16);
        append_cmd(ok, l, 1, 16);
        CHECK(list_macho_load_commands(ok).commands.size() == 1);
    }
    {
        // 32 位 12 字节（4 对齐但非 8 对齐）合法。
        const Layout l{false, false};
        auto b = thin_header(l, 1, 12);
        append_cmd(b, l, 1, 12);
        CHECK(list_macho_load_commands(b).commands.size() == 1);
    }
}

TEST_CASE("ncmds 多于 sizeofcmds 可容纳时停在声明范围") {
    const Layout l{true, true};
    auto b = thin_header(l, 5, 16);
    append_cmd(b, l, 1, 8);
    append_cmd(b, l, 2, 8);
    append_cmd(b, l, 3, 8);
    const auto listed = list_macho_load_commands(b);
    REQUIRE(listed.commands.size() == 2);
    CHECK(listed.commands[1].cmd == 2);
}

TEST_CASE("sizeofcmds 多于 ncmds 时只列 ncmds 条") {
    const Layout l{true, true};
    auto b = thin_header(l, 1, 32);
    append_cmd(b, l, 1, 8);
    append_cmd(b, l, 2, 8);
    append_cmd(b, l, 3, 16);
    const auto listed = list_macho_load_commands(b);
    REQUIRE(listed.commands.size() == 1);
    CHECK(listed.commands[0].cmd == 1);
}

TEST_CASE("命令跨越 sizeofcmds 声明终点时不列入") {
    const Layout l{false, true};
    auto b = thin_header(l, 2, 8 + 12);
    append_cmd(b, l, 1, 8);
    append_cmd(b, l, 2, 16);
    const auto listed = list_macho_load_commands(b);
    REQUIRE(listed.commands.size() == 1);
}

TEST_CASE("越界：声明合法但文件截断时保留完整项") {
    const Layout l{true, false};
    auto b = thin_header(l, 2, 0xFFFFFFF8u);
    append_cmd(b, l, 1, 8);
    // 第二条只写 8 字节头，cmdsize 声明近 4GiB：不得据此分配，也不列入。
    b.resize(b.size() + 8, 0);
    put32(b, 40, 2, l.little);
    put32(b, 44, 0xFFFFFFF0u, l.little);
    const auto listed = list_macho_load_commands(b);
    REQUIRE(listed.commands.size() == 1);
    CHECK(listed.commands[0].offset == 32);

    auto in = as_stream(b);
    const auto streamed = list_macho_load_commands(in, b, b.size(), b.size());
    CHECK(streamed.commands.size() == 1);
    CHECK(streamed.extra_bytes_read == 0);
}

TEST_CASE("sizeofcmds 与 ncmds 取最大值不溢出") {
    const Layout l{true, true};
    auto b = thin_header(l, 0xFFFFFFFFu, 0xFFFFFFFFu);
    append_cmd(b, l, 1, 8);
    append_cmd(b, l, 2, 16);
    const auto listed = list_macho_load_commands(b);
    REQUIRE(listed.commands.size() == 2);
    CHECK(listed.commands[1].offset == 40);
}

TEST_CASE("超过 100000 项时停在上限") {
    const Layout l{false, true};
    const std::size_t count = kMaxMachoLoadCommands + 1;
    auto b = thin_header(l, static_cast<std::uint32_t>(count), static_cast<std::uint32_t>(count * 8));
    b.reserve(28 + count * 8);
    for (std::size_t i = 0; i < count; ++i) {
        append_cmd(b, l, static_cast<std::uint32_t>(i), 8);
    }
    const auto listed = list_macho_load_commands(b);
    REQUIRE(listed.commands.size() == kMaxMachoLoadCommands);
    CHECK(listed.commands.back().cmd == kMaxMachoLoadCommands - 1);
    CHECK(listed.commands.back().offset == 28 + (kMaxMachoLoadCommands - 1) * 8);

    auto in = as_stream(b);
    const auto report = inspect_stream(in, "many", b.size(), std::nullopt, true, lc_flags());
    CHECK(report.exit_code == 0);
    REQUIRE(report.macho);
    REQUIRE(report.macho->load_commands);
    CHECK(report.macho->load_commands->size() == kMaxMachoLoadCommands);
    // 只读命令头：前缀 64KiB 之后每条 8 字节，均为命令头本身，第 100001 条不读。
    REQUIRE(report.bytes_read);
    CHECK(*report.bytes_read == 28 + kMaxMachoLoadCommands * 8);
}

TEST_CASE("可 seek 大 payload 跳读且 bytes_read 不含 payload") {
    constexpr std::uint32_t kBig = 80000;
    const Layout l{true, true};
    auto b = thin_header(l, 2, kBig + 16);
    append_cmd(b, l, 0x19, kBig, 0x5A);
    append_cmd(b, l, 0x80000028u, 16, 0x77);
    REQUIRE(b.size() == 32 + kBig + 16);

    auto direct = as_stream(b);
    const std::span<const unsigned char> prefix(b.data(), kPrefixLimit);
    const auto listed = list_macho_load_commands(direct, prefix, b.size(), kPrefixLimit);
    REQUIRE(listed.commands.size() == 2);
    CHECK(listed.commands[0].offset == 32);
    CHECK(listed.commands[0].size == kBig);
    CHECK(listed.commands[1].cmd == 0x80000028u);
    CHECK(listed.commands[1].offset == 32 + kBig);
    CHECK(listed.extra_bytes_read == 8);

    auto in = as_stream(b);
    const auto report = inspect_stream(in, "big", b.size(), std::nullopt, true, lc_flags());
    CHECK(report.exit_code == 0);
    REQUIRE(report.macho);
    REQUIRE(report.macho->load_commands);
    CHECK(report.macho->load_commands->size() == 2);
    REQUIRE(report.bytes_read);
    CHECK(*report.bytes_read == static_cast<std::uint64_t>(kPrefixLimit) + 8);
    CHECK(*report.bytes_read < b.size());
}

TEST_CASE("可 seek 时尾部命令超出文件：保留此前项并只计入已读命令头") {
    constexpr std::uint32_t kBig = 70000;
    const Layout l{false, false};
    auto b = thin_header(l, 3, kBig + 16 + 8);
    append_cmd(b, l, 1, kBig, 0);
    append_cmd(b, l, 2, 8);
    put32(b, b.size() - 4, 16, l.little);
    b.push_back(0);
    b.push_back(0);
    b.push_back(0);
    auto in = as_stream(b);
    const auto report = inspect_stream(in, "trunc", b.size(), std::nullopt, true, lc_flags());
    CHECK(report.exit_code == 0);
    REQUIRE(report.macho);
    REQUIRE(report.macho->load_commands);
    CHECK(report.macho->load_commands->size() == 1);
    CHECK(report.bytes_read == static_cast<std::uint64_t>(kPrefixLimit) + 8);
}

TEST_CASE("stdin 只用 64KiB 前缀：跨边界的命令不列入") {
    const Layout l{true, true};
    const std::uint32_t first = 65536 - 32 - 8;
    auto b = thin_header(l, 3, first + 8 + 8);
    append_cmd(b, l, 1, first, 0);
    append_cmd(b, l, 2, 8);
    REQUIRE(b.size() == kPrefixLimit);
    append_cmd(b, l, 3, 8);

    auto in = as_stream(b);
    const auto report = inspect_stream(in, "-", std::nullopt, std::nullopt, false, lc_flags());
    CHECK(report.exit_code == 0);
    REQUIRE(report.macho);
    REQUIRE(report.macho->load_commands);
    REQUIRE(report.macho->load_commands->size() == 2);
    CHECK((*report.macho->load_commands)[1].offset == 65528);
    CHECK(report.bytes_read == static_cast<std::uint64_t>(kPrefixLimit));

    auto exact = b;
    exact.resize(kPrefixLimit);
    auto in_exact = as_stream(exact);
    const auto fit = inspect_stream(in_exact, "-", std::nullopt, std::nullopt, false, lc_flags());
    REQUIRE(fit.macho);
    REQUIRE(fit.macho->load_commands);
    CHECK(fit.macho->load_commands->size() == 2);

    exact.pop_back();
    auto in_short = as_stream(exact);
    const auto cut = inspect_stream(in_short, "-", std::nullopt, std::nullopt, false, lc_flags());
    REQUIRE(cut.macho);
    REQUIRE(cut.macho->load_commands);
    CHECK(cut.macho->load_commands->size() == 1);
}

TEST_CASE("不开 --load-commands 时不出现 load_commands") {
    const Layout l{true, true};
    auto b = thin_header(l, 1, 8);
    append_cmd(b, l, 1, 8);
    auto in = as_stream(b);
    const auto report = inspect_stream(in, "plain", b.size(), std::nullopt, true, {});
    CHECK(report.kind == "macho");
    REQUIRE(report.macho);
    CHECK_FALSE(report.macho->load_commands.has_value());
    CHECK(report.bytes_read == b.size());
}

TEST_CASE("非 macho 忽略 --load-commands") {
    const std::vector<unsigned char> text{'h', 'e', 'l', 'l', 'o'};
    auto in = as_stream(text);
    const auto report = inspect_stream(in, "a.txt", text.size(), std::nullopt, true, lc_flags());
    CHECK(report.exit_code == 0);
    CHECK(report.kind == "text");
    CHECK_FALSE(report.macho);
}

namespace {

constexpr std::uint32_t kLcLoad = 0x0000000cu;
constexpr std::uint32_t kLcId = 0x0000000du;
constexpr std::uint32_t kLcWeak = 0x80000018u;
constexpr std::uint32_t kLcRpath = 0x8000001cu;
constexpr std::uint32_t kLcReexport = 0x8000001fu;
constexpr std::uint32_t kLcLazy = 0x00000020u;
constexpr std::uint32_t kLcUpward = 0x80000023u;

headx::core::InspectFlags link_flags(bool commands = false) {
    headx::core::InspectFlags f;
    f.list_macho_links = true;
    f.list_macho_load_commands = commands;
    return f;
}

std::uint32_t align_up(std::uint32_t n, std::uint32_t align) {
    return (n + align - 1u) & ~(align - 1u);
}

std::uint32_t link_cmdsize(Layout l, std::uint32_t fixed, std::size_t name_len, bool nul = true) {
    const std::uint32_t raw = fixed + static_cast<std::uint32_t>(name_len) + (nul ? 1u : 0u);
    return align_up(std::max(raw, fixed), l.bits64 ? 8u : 4u);
}

// 把名称放在固定结构之后。str_off_override 用于指向头部或越界。
std::size_t append_link(std::vector<unsigned char>& b, Layout l, std::uint32_t cmd, std::string_view name,
                        std::uint32_t timestamp, std::uint32_t current, std::uint32_t compat, std::uint32_t cmdsize,
                        std::uint32_t str_off, bool write_nul) {
    const std::size_t at = b.size();
    append_cmd(b, l, cmd, cmdsize, 0);
    const bool dylib = cmd != kLcRpath;
    if (dylib && cmdsize >= 24) {
        put32(b, at + 12, timestamp, l.little);
        put32(b, at + 16, current, l.little);
        put32(b, at + 20, compat, l.little);
    }
    if (cmdsize >= 12) {
        put32(b, at + 8, str_off, l.little);
    }
    if (str_off >= 8 && str_off < cmdsize) {
        const std::size_t pos = at + str_off;
        const std::size_t room = static_cast<std::size_t>(cmdsize - str_off);
        const std::size_t n = std::min(name.size(), room);
        for (std::size_t i = 0; i < n; ++i) {
            b[pos + i] = static_cast<unsigned char>(name[i]);
        }
        if (write_nul && n < room) {
            b[pos + n] = 0;
        }
    }
    return at;
}

std::size_t append_good_link(std::vector<unsigned char>& b, Layout l, std::uint32_t cmd, std::string_view name,
                             std::uint32_t timestamp = 2, std::uint32_t current = 0x00010203u,
                             std::uint32_t compat = 0x00010000u) {
    const std::uint32_t fixed = cmd == kLcRpath ? 12u : 24u;
    const std::uint32_t size = link_cmdsize(l, fixed, name.size());
    return append_link(b, l, cmd, name, timestamp, current, compat, size, fixed, true);
}

}  // namespace

TEST_CASE("四种 thin 布局列出全部链接命令并跳过未知与高位未知") {
    const Layout variants[] = {{false, true}, {false, false}, {true, true}, {true, false}};
    const std::string utf8 = std::string("lib/") + "\xE5\xBA\x93" + ".dylib";
    for (const auto l : variants) {
        CAPTURE(l.bits64);
        CAPTURE(l.little);
        auto b = thin_header(l, 0, 0);
        const std::uint64_t hdr = l.bits64 ? 32 : 28;
        struct Item {
            std::uint32_t cmd;
            const char* kind;
            std::string name;
            bool link;
        };
        const Item items[] = {
            {kLcLoad, "load", "/usr/lib/libSystem.B.dylib", true},
            {0x19u, "", "", false},
            {kLcId, "id", utf8, true},
            {kLcWeak, "weak", "/usr/lib/libweak.dylib", true},
            {0x80000022u, "", "", false},
            {kLcReexport, "reexport", "/usr/lib/libreexport.dylib", true},
            {kLcLazy, "lazy", "", true},
            {kLcUpward, "upward", "@rpath/libup.dylib", true},
            {kLcRpath, "rpath", "@loader_path/../Frameworks", true},
            {0x8000000cu, "", "", false},
        };
        std::uint32_t sizeofcmds = 0;
        std::uint32_t ncmds = 0;
        for (const auto& item : items) {
            if (!item.link) {
                const std::uint32_t sz = l.bits64 ? 8u : 8u;
                append_cmd(b, l, item.cmd, sz);
                sizeofcmds += sz;
            } else if (item.cmd == kLcRpath) {
                append_good_link(b, l, item.cmd, item.name, 0, 0, 0);
                sizeofcmds += link_cmdsize(l, 12, item.name.size());
            } else {
                append_good_link(b, l, item.cmd, item.name);
                sizeofcmds += link_cmdsize(l, 24, item.name.size());
            }
            ++ncmds;
        }
        put32(b, 16, ncmds, l.little);
        put32(b, 20, sizeofcmds, l.little);

        const auto listed = list_macho_load_commands(b, true);
        CHECK(listed.commands.size() == ncmds);
        REQUIRE(listed.links.size() == 7);
        CHECK(listed.extra_bytes_read == 0);
        std::size_t li = 0;
        std::uint64_t expect_off = hdr;
        for (const auto& item : items) {
            const std::uint32_t sz =
                item.link ? link_cmdsize(l, item.cmd == kLcRpath ? 12u : 24u, item.name.size()) : 8u;
            if (item.link) {
                const auto& link = listed.links[li++];
                CHECK(link.kind == item.kind);
                CHECK(link.cmd == item.cmd);
                CHECK(link.offset == expect_off);
                CHECK(link.size == sz);
                REQUIRE(link.name);
                CHECK(*link.name == item.name);
                if (item.cmd == kLcRpath) {
                    CHECK_FALSE(link.timestamp);
                    CHECK_FALSE(link.current_version);
                    CHECK_FALSE(link.compatibility_version);
                } else {
                    CHECK(link.timestamp == 2);
                    CHECK(link.current_version == 0x00010203u);
                    CHECK(link.compatibility_version == 0x00010000u);
                }
            }
            expect_off += sz;
        }

        auto in = as_stream(b);
        const auto report = inspect_stream(in, "links", b.size(), std::nullopt, true, link_flags(true));
        CHECK(report.exit_code == 0);
        REQUIRE(report.macho);
        REQUIRE(report.macho->links);
        CHECK(report.macho->links->size() == 7);
        REQUIRE(report.macho->load_commands);
        CHECK(report.macho->load_commands->size() == ncmds);
        CHECK(report.bytes_read == b.size());
    }
}

TEST_CASE("短结构、头部偏移、越界与无 NUL 保留条目并继续") {
    const Layout l{true, true};
    auto b = thin_header(l, 5, 0);
    append_link(b, l, kLcLoad, "", 9, 1, 1, 16, 24, false);
    const std::uint32_t bad_off_size = 32;
    append_link(b, l, kLcId, "nope", 3, 4, 5, bad_off_size, 4, true);
    append_link(b, l, kLcWeak, "out", 6, 7, 8, 32, 32, true);
    append_link(b, l, kLcLazy, "ABCDEFGH", 1, 2, 3, 32, 24, false);
    append_good_link(b, l, kLcLoad, "ok.dylib");
    const std::uint32_t sizeofcmds = static_cast<std::uint32_t>(b.size() - 32);
    put32(b, 16, 5, l.little);
    put32(b, 20, sizeofcmds, l.little);

    const auto listed = list_macho_load_commands(b, true);
    REQUIRE(listed.links.size() == 5);
    CHECK_FALSE(listed.links[0].name);
    CHECK_FALSE(listed.links[0].timestamp);
    CHECK(listed.links[1].timestamp == 3);
    CHECK(listed.links[1].current_version == 4);
    CHECK_FALSE(listed.links[1].name);
    CHECK(listed.links[2].timestamp == 6);
    CHECK_FALSE(listed.links[2].name);
    CHECK(listed.links[3].current_version == 2);
    CHECK_FALSE(listed.links[3].name);
    REQUIRE(listed.links[4].name);
    CHECK(*listed.links[4].name == "ok.dylib");
}

TEST_CASE("非法 UTF-8 名称置 null，不用替换字符") {
    const Layout l{false, false};
    const std::string bad("\xC0\x80\xFF", 3);
    auto b = thin_header(l, 1, 0);
    append_good_link(b, l, kLcLoad, bad);
    const std::uint32_t sz = link_cmdsize(l, 24, bad.size());
    put32(b, 16, 1, l.little);
    put32(b, 20, sz, l.little);
    const auto listed = list_macho_load_commands(b, true);
    REQUIRE(listed.links.size() == 1);
    CHECK_FALSE(listed.links[0].name);
    CHECK(listed.links[0].timestamp == 2);
    auto in = as_stream(b);
    const auto report = inspect_stream(in, "badutf", b.size(), std::nullopt, true, link_flags());
    REQUIRE(report.macho);
    REQUIRE(report.macho->links);
    REQUIRE(report.macho->links->size() == 1);
    CHECK_FALSE((*report.macho->links)[0].name);
}

TEST_CASE("命令头损坏仍停止，元数据损坏不停止") {
    const Layout l{true, false};
    auto stop = thin_header(l, 3, 24);
    append_good_link(stop, l, kLcLoad, "a");
    append_cmd(stop, l, kLcId, 8);
    put32(stop, stop.size() - 4, 3, l.little);
    append_good_link(stop, l, kLcWeak, "b");
    put32(stop, 16, 3, l.little);
    put32(stop, 20, static_cast<std::uint32_t>(stop.size() - 32), l.little);
    const auto stopped = list_macho_load_commands(stop, true);
    CHECK(stopped.commands.size() == 1);
    CHECK(stopped.links.size() == 1);

    auto cont = thin_header(l, 2, 0);
    append_link(cont, l, kLcLoad, "", 0, 0, 0, 8, 24, false);
    append_good_link(cont, l, kLcId, "next");
    put32(cont, 16, 2, l.little);
    put32(cont, 20, static_cast<std::uint32_t>(cont.size() - 32), l.little);
    const auto kept = list_macho_load_commands(cont, true);
    REQUIRE(kept.links.size() == 2);
    CHECK_FALSE(kept.links[0].name);
    REQUIRE(kept.links[1].name);
    CHECK(*kept.links[1].name == "next");
}

TEST_CASE("sizeofcmds 高位不回绕，第一条链接仍可读") {
    const Layout l{true, true};
    auto b = thin_header(l, 2, 0xFFFFFFF0u);
    append_good_link(b, l, kLcLoad, "edge");
    append_cmd(b, l, 1, 8);
    const auto listed = list_macho_load_commands(b, true);
    REQUIRE(listed.links.size() == 1);
    REQUIRE(listed.links[0].name);
    CHECK(*listed.links[0].name == "edge");
    CHECK(listed.commands.size() == 2);
}

TEST_CASE("可 seek 大间隙只随机读取固定字段和名称") {
    constexpr std::uint32_t kGap = 80000;
    const Layout l{true, true};
    const std::string name = "libfoo.dylib";
    const std::uint32_t dylib_size = link_cmdsize(l, 24, name.size());
    auto b = thin_header(l, 2, kGap + dylib_size);
    append_cmd(b, l, 0x19u, kGap, 0x5A);
    append_good_link(b, l, kLcLoad, name);
    REQUIRE(b.size() == 32 + kGap + dylib_size);

    auto direct = as_stream(b);
    const std::span<const unsigned char> prefix(b.data(), kPrefixLimit);
    const auto listed = list_macho_load_commands(direct, prefix, b.size(), kPrefixLimit, true);
    REQUIRE(listed.links.size() == 1);
    REQUIRE(listed.links[0].name);
    CHECK(*listed.links[0].name == name);
    CHECK(listed.links[0].offset == 32 + kGap);
    const std::uint64_t room = dylib_size - 24;
    CHECK(listed.extra_bytes_read == 8 + 16 + room);
    CHECK(listed.extra_bytes_read < kGap);

    auto in = as_stream(b);
    const auto both = inspect_stream(in, "gap", b.size(), std::nullopt, true, link_flags(true));
    auto in2 = as_stream(b);
    const auto only = inspect_stream(in2, "gap", b.size(), std::nullopt, true, link_flags(false));
    REQUIRE(both.bytes_read);
    REQUIRE(only.bytes_read);
    CHECK(*both.bytes_read == static_cast<std::uint64_t>(kPrefixLimit) + 8 + 16 + room);
    CHECK(*both.bytes_read == *only.bytes_read);
    CHECK(*both.bytes_read < b.size());
    REQUIRE(both.macho->load_commands);
    CHECK(both.macho->load_commands->size() == 2);
    CHECK_FALSE(only.macho->load_commands);
}

TEST_CASE("stdin 前缀不足不继续读，名称缺失为 null") {
    const Layout l{true, true};
    auto b = thin_header(l, 3, 0);
    append_good_link(b, l, kLcLoad, "inside");
    REQUIRE(b.size() < kPrefixLimit);
    REQUIRE((kPrefixLimit - b.size()) % 8 == 0);
    const std::uint32_t have = static_cast<std::uint32_t>(b.size() - 32);
    const std::uint32_t gap = static_cast<std::uint32_t>(kPrefixLimit - b.size());
    append_cmd(b, l, 0x19u, gap, 0);
    append_good_link(b, l, kLcId, "outside");
    const std::uint32_t outside = link_cmdsize(l, 24, std::string("outside").size());
    put32(b, 16, 3, l.little);
    put32(b, 20, have + gap + outside, l.little);
    REQUIRE(b.size() > kPrefixLimit);

    auto file = as_stream(b);
    const auto on_disk = inspect_stream(file, "disk", b.size(), std::nullopt, true, link_flags());
    REQUIRE(on_disk.macho->links);
    REQUIRE(on_disk.macho->links->size() == 2);
    CHECK((*on_disk.macho->links)[1].name == "outside");

    auto stdin_in = as_stream(b);
    const auto via_stdin = inspect_stream(stdin_in, "-", std::nullopt, std::nullopt, false, link_flags());
    CHECK(via_stdin.exit_code == 0);
    CHECK(via_stdin.bytes_read == static_cast<std::uint64_t>(kPrefixLimit));
    REQUIRE(via_stdin.macho->links);
    REQUIRE(via_stdin.macho->links->size() == 1);
    CHECK((*via_stdin.macho->links)[0].name == "inside");

    auto cut_name = thin_header(l, 1, 32);
    append_link(cut_name, l, kLcLoad, "ABCDEFGH", 1, 2, 3, 32, 24, false);
    auto cut_in = as_stream(cut_name);
    const auto cut = inspect_stream(cut_in, "-", std::nullopt, std::nullopt, false, link_flags());
    REQUIRE(cut.macho->links);
    REQUIRE(cut.macho->links->size() == 1);
    CHECK_FALSE((*cut.macho->links)[0].name);
    CHECK((*cut.macho->links)[0].timestamp == 1);
    CHECK(cut.bytes_read == cut_name.size());
}

TEST_CASE("名称预算耗尽后仍继续列出后续链接") {
    const Layout l{true, true};
    const std::string name(4096, 'B');
    const std::uint32_t cmdsize = link_cmdsize(l, 24, name.size());
    REQUIRE(cmdsize == 4128);
    constexpr std::uint32_t kCount = 257;
    auto b = thin_header(l, kCount, kCount * cmdsize);
    for (std::uint32_t i = 0; i < kCount; ++i) {
        append_good_link(b, l, kLcLoad, name, i, 0x00010000u, 0x00010000u);
    }
    auto in = as_stream(b);
    const auto report = inspect_stream(in, "budget", b.size(), std::nullopt, true, link_flags());
    CHECK(report.exit_code == 0);
    REQUIRE(report.macho->links);
    REQUIRE(report.macho->links->size() == kCount);
    REQUIRE((*report.macho->links)[0].name);
    CHECK((*report.macho->links)[0].name->size() == 4096);
    REQUIRE((*report.macho->links)[254].name);
    CHECK_FALSE((*report.macho->links)[255].name);
    CHECK((*report.macho->links)[255].timestamp == 255);
    CHECK_FALSE((*report.macho->links)[256].name);
    CHECK((*report.macho->links)[256].timestamp == 256);
    REQUIRE(report.bytes_read);
    CHECK(*report.bytes_read > kPrefixLimit);
    CHECK(*report.bytes_read < b.size());
}

TEST_CASE("fat 的 links 为空且不进入 slice") {
    const std::vector<unsigned char> fat{0xCA, 0xFE, 0xBA, 0xBE, 0x00, 0x00, 0x00, 0x01};
    auto in = as_stream(fat);
    const auto report = inspect_stream(in, "fat", fat.size(), std::nullopt, true, link_flags(true));
    CHECK(report.kind == "macho");
    REQUIRE(report.macho);
    CHECK(report.macho->fat);
    REQUIRE(report.macho->links);
    CHECK(report.macho->links->empty());
    REQUIRE(report.macho->load_commands);
    CHECK(report.macho->load_commands->empty());
}

TEST_CASE("不开 --macho-links 时不出现 links") {
    const Layout l{true, true};
    auto b = thin_header(l, 1, 0);
    append_good_link(b, l, kLcLoad, "hidden");
    put32(b, 16, 1, l.little);
    put32(b, 20, static_cast<std::uint32_t>(b.size() - 32), l.little);
    auto in = as_stream(b);
    const auto report = inspect_stream(in, "plain", b.size(), std::nullopt, true, {});
    REQUIRE(report.macho);
    CHECK_FALSE(report.macho->links.has_value());
    CHECK_FALSE(report.macho->load_commands.has_value());
}

TEST_CASE("非 macho 忽略 --macho-links") {
    const std::vector<unsigned char> text{'h', 'i'};
    auto in = as_stream(text);
    const auto report = inspect_stream(in, "t", text.size(), std::nullopt, true, link_flags());
    CHECK(report.kind == "text");
    CHECK_FALSE(report.macho);
}
