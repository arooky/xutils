#include "core/macho_load_commands.hpp"
#include "core/sniff.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <span>
#include <sstream>
#include <string>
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
