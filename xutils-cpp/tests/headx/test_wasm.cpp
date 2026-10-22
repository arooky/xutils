#include "core/sniff.hpp"
#include "core/wasm_sections.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <sstream>
#include <string>
#include <vector>

using headx::core::kMaxWasmSections;
using headx::core::kPrefixLimit;
using headx::core::inspect_stream;
using headx::core::list_wasm_sections;

namespace {

std::vector<unsigned char> wasm_header(std::uint32_t version) {
    return {0x00, 0x61, 0x73, 0x6d, static_cast<unsigned char>(version),
            static_cast<unsigned char>(version >> 8), static_cast<unsigned char>(version >> 16),
            static_cast<unsigned char>(version >> 24)};
}

void append_section(std::vector<unsigned char>& b, unsigned char id, const std::vector<unsigned char>& payload) {
    b.push_back(id);
    std::uint32_t n = static_cast<std::uint32_t>(payload.size());
    do {
        unsigned char byte = static_cast<unsigned char>(n & 0x7Fu);
        n >>= 7;
        if (n != 0) {
            byte = static_cast<unsigned char>(byte | 0x80u);
        }
        b.push_back(byte);
    } while (n != 0);
    b.insert(b.end(), payload.begin(), payload.end());
}

std::stringstream as_stream(const std::vector<unsigned char>& bytes) {
    return std::stringstream(std::string(reinterpret_cast<const char*>(bytes.data()), bytes.size()),
                             std::ios::in | std::ios::binary);
}

}  // namespace

TEST_CASE("空 WASM 模块 sections 为空") {
    const auto listed = list_wasm_sections(wasm_header(1));
    CHECK(listed.sections.empty());
    CHECK(listed.extra_bytes_read == 0);
}

TEST_CASE("多段、自定义段与零长度只记录数值") {
    auto b = wasm_header(1);
    append_section(b, 1, {});
    append_section(b, 0, {0x01, 'a', 0x00});
    append_section(b, 2, {0x01, 0x60, 0x00, 0x00});
    const auto listed = list_wasm_sections(b);
    REQUIRE(listed.sections.size() == 3);
    CHECK(listed.sections[0].id == 1);
    CHECK(listed.sections[0].offset == 8);
    CHECK(listed.sections[0].size == 0);
    CHECK(listed.sections[1].id == 0);
    CHECK(listed.sections[1].offset == 10);
    CHECK(listed.sections[1].size == 3);
    CHECK(listed.sections[2].id == 2);
    CHECK(listed.sections[2].offset == 15);
    CHECK(listed.sections[2].size == 4);
}

TEST_CASE("非最短 LEB128 零长度仍接受") {
    auto b = wasm_header(1);
    b.push_back(9);
    b.insert(b.end(), {0x80, 0x00});
    b.push_back(1);
    b.push_back(0);
    const auto listed = list_wasm_sections(b);
    REQUIRE(listed.sections.size() == 2);
    CHECK(listed.sections[0].id == 9);
    CHECK(listed.sections[0].offset == 8);
    CHECK(listed.sections[0].size == 0);
    CHECK(listed.sections[1].offset == 11);
    CHECK(listed.sections[1].size == 0);
}

TEST_CASE("LEB128 截断保留已收集项") {
    auto b = wasm_header(1);
    append_section(b, 1, {0x11});
    b.push_back(3);
    b.push_back(0x80);
    const auto listed = list_wasm_sections(b);
    REQUIRE(listed.sections.size() == 1);
    CHECK(listed.sections[0].id == 1);
    CHECK(listed.sections[0].size == 1);
}

TEST_CASE("第五字节高 4 位非 0 时停止") {
    auto b = wasm_header(1);
    append_section(b, 1, {});
    b.push_back(3);
    b.insert(b.end(), {0x80, 0x80, 0x80, 0x80, 0x10});
    const auto listed = list_wasm_sections(b);
    REQUIRE(listed.sections.size() == 1);
    CHECK(listed.sections[0].id == 1);
}

TEST_CASE("第五字节高 4 位为 0 的零长度可继续") {
    auto b = wasm_header(1);
    b.push_back(1);
    b.insert(b.end(), {0x80, 0x80, 0x80, 0x80, 0x00});
    b.push_back(2);
    b.push_back(0);
    const auto listed = list_wasm_sections(b);
    REQUIRE(listed.sections.size() == 2);
    CHECK(listed.sections[0].offset == 8);
    CHECK(listed.sections[0].size == 0);
    CHECK(listed.sections[1].id == 2);
    CHECK(listed.sections[1].offset == 14);
    CHECK(listed.sections[1].size == 0);
}

TEST_CASE("payload 超出已知范围时不列入该项") {
    auto b = wasm_header(1);
    append_section(b, 1, {0x22});
    b.push_back(5);
    b.push_back(5);
    b.push_back(0xAA);
    const auto listed = list_wasm_sections(b);
    REQUIRE(listed.sections.size() == 1);
    CHECK(listed.sections[0].id == 1);
}

TEST_CASE("声明接近 4GiB 的 payload 不分配") {
    auto b = wasm_header(1);
    b.push_back(1);
    b.insert(b.end(), {0xFF, 0xFF, 0xFF, 0xFF, 0x0F});
    const auto listed = list_wasm_sections(b);
    CHECK(listed.sections.empty());

    auto in = as_stream(b);
    const auto streamed = list_wasm_sections(in, b.size(), 0);
    CHECK(streamed.sections.empty());
    CHECK(streamed.extra_bytes_read == 6);
}

TEST_CASE("可 seek 大 payload 跳读且 bytes_read 不含 payload") {
    constexpr std::uint32_t kPayload = 70000;
    auto b = wasm_header(1);
    b.push_back(1);
    b.insert(b.end(), {0xF0, 0xA2, 0x04});
    b.resize(b.size() + kPayload, 0x5A);
    b.push_back(0);
    b.push_back(1);
    b.push_back(0x61);
    REQUIRE(b.size() == 70015);

    auto direct = as_stream(b);
    const auto listed = list_wasm_sections(direct, b.size(), kPrefixLimit);
    REQUIRE(listed.sections.size() == 2);
    CHECK(listed.sections[0].id == 1);
    CHECK(listed.sections[0].offset == 8);
    CHECK(listed.sections[0].size == kPayload);
    CHECK(listed.sections[1].id == 0);
    CHECK(listed.sections[1].offset == 70012);
    CHECK(listed.sections[1].size == 1);
    CHECK(listed.extra_bytes_read == 2);

    auto in = as_stream(b);
    headx::core::InspectFlags flags;
    flags.list_wasm_sections = true;
    const auto report = inspect_stream(in, "big.wasm", b.size(), std::nullopt, true, flags);
    CHECK(report.exit_code == 0);
    CHECK(report.kind == "wasm");
    REQUIRE(report.wasm);
    REQUIRE(report.wasm->sections);
    CHECK(report.wasm->sections->size() == 2);
    REQUIRE(report.bytes_read);
    CHECK(*report.bytes_read == static_cast<std::uint64_t>(kPrefixLimit) + 2);
    CHECK(*report.bytes_read < kPayload);
}

TEST_CASE("stdin 前缀边界只保留完整 section") {
    std::vector<unsigned char> prefix(kPrefixLimit, 0xAB);
    prefix[0] = 0x00;
    prefix[1] = 0x61;
    prefix[2] = 0x73;
    prefix[3] = 0x6d;
    prefix[4] = 1;
    prefix[5] = 0;
    prefix[6] = 0;
    prefix[7] = 0;
    prefix[8] = 1;
    prefix[9] = 4;
    prefix[10] = 1;
    prefix[11] = 2;
    prefix[12] = 3;
    prefix[13] = 4;
    prefix[14] = 2;
    prefix[15] = 0x80;
    prefix[16] = 0x80;
    prefix[17] = 0x04;

    const auto inside = list_wasm_sections(std::span<const unsigned char>(prefix.data(), prefix.size()));
    REQUIRE(inside.sections.size() == 1);
    CHECK(inside.sections[0].id == 1);
    CHECK(inside.sections[0].offset == 8);
    CHECK(inside.sections[0].size == 4);

    std::vector<unsigned char> longer = prefix;
    longer.insert(longer.end(), 64, 0xCD);
    auto in = as_stream(longer);
    headx::core::InspectFlags flags;
    flags.list_wasm_sections = true;
    const auto report = inspect_stream(in, "-", std::nullopt, std::nullopt, false, flags);
    CHECK(report.exit_code == 0);
    REQUIRE(report.wasm);
    REQUIRE(report.wasm->sections);
    CHECK(report.wasm->sections->size() == 1);
    CHECK(report.bytes_read == static_cast<std::uint64_t>(kPrefixLimit));
}

TEST_CASE("section 恰好落在 64KiB 边界时列入") {
    std::vector<unsigned char> exact(kPrefixLimit, 0);
    exact[0] = 0x00;
    exact[1] = 0x61;
    exact[2] = 0x73;
    exact[3] = 0x6d;
    exact[4] = 1;
    exact[8] = 7;
    exact[9] = 0xF4;
    exact[10] = 0xFF;
    exact[11] = 0x03;
    const auto fit = list_wasm_sections(exact);
    REQUIRE(fit.sections.size() == 1);
    CHECK(fit.sections[0].id == 7);
    CHECK(fit.sections[0].offset == 8);
    CHECK(fit.sections[0].size == 65524);

    exact.pop_back();
    const auto short_one = list_wasm_sections(exact);
    CHECK(short_one.sections.empty());
}

TEST_CASE("超过 100000 项时停在上限") {
    auto b = wasm_header(1);
    const std::size_t count = kMaxWasmSections + 1;
    b.reserve(8 + count * 2);
    for (std::size_t i = 0; i < count; ++i) {
        b.push_back(1);
        b.push_back(0);
    }
    const auto listed = list_wasm_sections(b);
    CHECK(listed.sections.size() == kMaxWasmSections);
    REQUIRE_FALSE(listed.sections.empty());
    CHECK(listed.sections.front().offset == 8);
    CHECK(listed.sections.back().offset == 8 + (kMaxWasmSections - 1) * 2);
    CHECK(listed.sections.back().id == 1);
    CHECK(listed.sections.back().size == 0);
}

TEST_CASE("非 version=1 输出空列表且不扫描") {
    auto b = wasm_header(2);
    append_section(b, 1, {0x01});
    auto in = as_stream(b);
    headx::core::InspectFlags flags;
    flags.list_wasm_sections = true;
    const auto report = inspect_stream(in, "v2.wasm", b.size(), std::nullopt, true, flags);
    CHECK(report.exit_code == 0);
    CHECK(report.kind == "wasm");
    REQUIRE(report.wasm);
    CHECK(report.wasm->version == 2);
    REQUIRE(report.wasm->sections);
    CHECK(report.wasm->sections->empty());
}

TEST_CASE("不开 --sections 时不出现 sections") {
    const auto b = wasm_header(1);
    auto in = as_stream(b);
    const auto report = inspect_stream(in, "plain.wasm", b.size(), std::nullopt, true, {});
    CHECK(report.kind == "wasm");
    REQUIRE(report.wasm);
    CHECK_FALSE(report.wasm->sections.has_value());
}

TEST_CASE("非 wasm 忽略 --sections") {
    const std::vector<unsigned char> text{'h', 'e', 'l', 'l', 'o'};
    auto in = as_stream(text);
    headx::core::InspectFlags flags;
    flags.list_wasm_sections = true;
    const auto report = inspect_stream(in, "a.txt", text.size(), std::nullopt, true, flags);
    CHECK(report.exit_code == 0);
    CHECK(report.kind == "text");
    CHECK_FALSE(report.wasm);
}
