#include "core/sniff.hpp"
#include "core/wasm_sections.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <sstream>
#include <string>
#include <vector>

using headx::core::kMaxWasmCustomNameBudget;
using headx::core::kMaxWasmCustomNameBytes;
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
    CHECK_FALSE(listed.sections[1].has_name);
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

    auto plain_in = as_stream(b);
    const auto plain = inspect_stream(plain_in, "big.wasm", b.size(), std::nullopt, true, flags);
    REQUIRE(plain.wasm);
    REQUIRE(plain.wasm->sections);
    headx::core::InspectFlags hex_flags = flags;
    hex_flags.hex_bytes = 4096;
    auto hex_in = as_stream(b);
    const auto hexed = inspect_stream(hex_in, "big.wasm", b.size(), std::nullopt, true, hex_flags);
    CHECK(hexed.bytes_read == plain.bytes_read);
    REQUIRE(hexed.wasm);
    REQUIRE(hexed.wasm->sections);
    CHECK(hexed.wasm->sections->size() == plain.wasm->sections->size());
    CHECK(hexed.wasm->sections->at(0).id == plain.wasm->sections->at(0).id);
    CHECK(hexed.wasm->sections->at(0).offset == plain.wasm->sections->at(0).offset);
    CHECK(hexed.wasm->sections->at(0).size == plain.wasm->sections->at(0).size);
    REQUIRE(hexed.hex);
    CHECK(hexed.hex->substr(0, 16) == "0061736d01000000");
    CHECK(hexed.hex->size() == 8192);
    CHECK_FALSE(plain.hex.has_value());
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

TEST_CASE("自定义节名称：空名、中文、控制字符与五字节 LEB") {
    static_assert(kMaxWasmCustomNameBytes == 4096);
    static_assert(kMaxWasmCustomNameBudget == 1024ull * 1024ull);

    auto empty = wasm_header(1);
    append_section(empty, 0, {0x00, 0x11, 0x22});
    append_section(empty, 1, {});
    const auto empty_listed = list_wasm_sections(empty, true);
    REQUIRE(empty_listed.sections.size() == 2);
    CHECK(empty_listed.sections[0].has_name);
    REQUIRE(empty_listed.sections[0].name);
    CHECK(empty_listed.sections[0].name->empty());
    CHECK(empty_listed.sections[0].size == 3);
    CHECK_FALSE(empty_listed.sections[1].has_name);

    auto zh = wasm_header(1);
    append_section(zh, 0, {0x03, 0xE8, 0x8A, 0x82});
    const auto zh_listed = list_wasm_sections(zh, true);
    REQUIRE(zh_listed.sections.size() == 1);
    REQUIRE(zh_listed.sections[0].name);
    CHECK(*zh_listed.sections[0].name == "节");

    auto ctrl = wasm_header(1);
    append_section(ctrl, 0, {0x02, 0x1B, 0x0A});
    const auto ctrl_listed = list_wasm_sections(ctrl, true);
    REQUIRE(ctrl_listed.sections.size() == 1);
    REQUIRE(ctrl_listed.sections[0].name);
    CHECK(*ctrl_listed.sections[0].name == std::string("\x1b\n", 2));

    auto wide = wasm_header(1);
    append_section(wide, 0, {0x81, 0x80, 0x80, 0x80, 0x00, 'Q'});
    append_section(wide, 3, {});
    const auto wide_listed = list_wasm_sections(wide, true);
    REQUIRE(wide_listed.sections.size() == 2);
    CHECK(wide_listed.sections[0].offset == 8);
    CHECK(wide_listed.sections[0].size == 6);
    REQUIRE(wide_listed.sections[0].name);
    CHECK(*wide_listed.sections[0].name == "Q");
    CHECK(wide_listed.sections[1].id == 3);
    CHECK(wide_listed.sections[1].offset == 16);
    CHECK_FALSE(wide_listed.sections[1].has_name);
}

TEST_CASE("坏名称保留索引并从下一节边界继续") {
    auto bad = wasm_header(1);
    append_section(bad, 0, {0x01, 0xFF});
    append_section(bad, 2, {0x00});
    const auto utf8 = list_wasm_sections(bad, true);
    REQUIRE(utf8.sections.size() == 2);
    CHECK(utf8.sections[0].has_name);
    CHECK_FALSE(utf8.sections[0].name);
    CHECK(utf8.sections[0].size == 2);
    CHECK(utf8.sections[1].id == 2);
    CHECK(utf8.sections[1].offset == 12);
    CHECK(utf8.sections[1].size == 1);
    CHECK_FALSE(utf8.sections[1].has_name);

    auto overlong = wasm_header(1);
    append_section(overlong, 0, {0x02, 0xC0, 0x80});
    append_section(overlong, 1, {});
    const auto over = list_wasm_sections(overlong, true);
    REQUIRE(over.sections.size() == 2);
    CHECK_FALSE(over.sections[0].name);
    CHECK(over.sections[1].id == 1);
    CHECK(over.sections[1].offset == 13);

    auto cross = wasm_header(1);
    append_section(cross, 0, {0x05, 0x41});
    append_section(cross, 1, {});
    const auto crossed = list_wasm_sections(cross, true);
    REQUIRE(crossed.sections.size() == 2);
    CHECK(crossed.sections[0].offset == 8);
    CHECK(crossed.sections[0].size == 2);
    CHECK_FALSE(crossed.sections[0].name);
    CHECK(crossed.sections[1].id == 1);
    CHECK(crossed.sections[1].offset == 12);
    CHECK(crossed.sections[1].size == 0);

    auto leb = wasm_header(1);
    append_section(leb, 0, {0x80, 0x80, 0x80, 0x80, 0x10});
    append_section(leb, 4, {});
    const auto bad_leb = list_wasm_sections(leb, true);
    REQUIRE(bad_leb.sections.size() == 2);
    CHECK_FALSE(bad_leb.sections[0].name);
    CHECK(bad_leb.sections[0].size == 5);
    CHECK(bad_leb.sections[1].id == 4);
    CHECK(bad_leb.sections[1].offset == 15);

    auto none = wasm_header(1);
    append_section(none, 0, {});
    append_section(none, 1, {0x7F});
    const auto empty_payload = list_wasm_sections(none, true);
    REQUIRE(empty_payload.sections.size() == 2);
    CHECK(empty_payload.sections[0].has_name);
    CHECK_FALSE(empty_payload.sections[0].name);
    CHECK(empty_payload.sections[1].offset == 10);
    CHECK_FALSE(empty_payload.sections[1].has_name);
}

TEST_CASE("名称超过 4096 不读取正文") {
    auto too_big = wasm_header(1);
    too_big.push_back(0);
    too_big.insert(too_big.end(), {0x83, 0x20});
    too_big.insert(too_big.end(), {0x81, 0x20});
    too_big.resize(too_big.size() + 4097, 'Z');
    too_big.push_back(1);
    too_big.push_back(0);
    auto in = as_stream(too_big);
    const auto listed = list_wasm_sections(in, too_big.size(), 0, true);
    REQUIRE(listed.sections.size() == 2);
    CHECK(listed.sections[0].size == 4099);
    CHECK(listed.sections[0].has_name);
    CHECK_FALSE(listed.sections[0].name);
    CHECK(listed.sections[1].id == 1);
    CHECK(listed.sections[1].offset == 8 + 1 + 2 + 4099);
    CHECK(listed.extra_bytes_read == 7);

    std::vector<unsigned char> exact_name(4096, 'b');
    auto fit = wasm_header(1);
    fit.push_back(0);
    fit.insert(fit.end(), {0x82, 0x20});
    fit.insert(fit.end(), {0x80, 0x20});
    fit.insert(fit.end(), exact_name.begin(), exact_name.end());
    fit.push_back(1);
    fit.push_back(0);
    auto fit_in = as_stream(fit);
    const auto fitted = list_wasm_sections(fit_in, fit.size(), 0, true);
    REQUIRE(fitted.sections.size() == 2);
    REQUIRE(fitted.sections[0].name);
    CHECK(fitted.sections[0].name->size() == 4096);
    CHECK(fitted.sections[0].name->front() == 'b');
    CHECK_FALSE(fitted.sections[1].has_name);
    CHECK(fitted.extra_bytes_read == 4103);
}

TEST_CASE("名称预算用尽后仍列出后续节") {
    constexpr std::size_t kFull = 65536;
    auto b = wasm_header(1);
    b.reserve(8 + kFull * 18 + 8);
    const std::string name(15, 'a');
    for (std::size_t i = 0; i < kFull; ++i) {
        append_section(b, 0, {0x0F, 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a'});
    }
    append_section(b, 0, {0x01, 'Z'});
    append_section(b, 1, {});
    const auto listed = list_wasm_sections(b, true);
    REQUIRE(listed.sections.size() == kFull + 2);
    REQUIRE(listed.sections[kFull - 1].name);
    CHECK(listed.sections[kFull - 1].name->size() == 15);
    CHECK(listed.sections[kFull].id == 0);
    CHECK(listed.sections[kFull].has_name);
    CHECK_FALSE(listed.sections[kFull].name);
    CHECK(listed.sections[kFull].offset == 8 + kFull * 18);
    CHECK(listed.sections[kFull + 1].id == 1);
    CHECK(listed.sections[kFull + 1].offset == 8 + kFull * 18 + 4);
    CHECK_FALSE(listed.sections[kFull + 1].has_name);

    constexpr std::size_t kAlmost = 65535;
    auto mid = wasm_header(1);
    mid.reserve(8 + kAlmost * 18 + 32);
    for (std::size_t i = 0; i < kAlmost; ++i) {
        append_section(mid, 0, {0x0F, 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a', 'a'});
    }
    std::vector<unsigned char> long_name = {0x14};
    long_name.resize(21, 'c');
    const auto failed_at = mid.size();
    append_section(mid, 0, long_name);
    const auto next_at = mid.size();
    append_section(mid, 7, {0x01});
    const auto partial = list_wasm_sections(mid, true);
    REQUIRE(partial.sections.size() == kAlmost + 2);
    CHECK_FALSE(partial.sections[kAlmost].name);
    CHECK(partial.sections[kAlmost].offset == failed_at);
    CHECK(partial.sections[kAlmost].size == 21);
    CHECK(partial.sections[kAlmost + 1].id == 7);
    CHECK(partial.sections[kAlmost + 1].offset == next_at);
    (void)name;
}

TEST_CASE("可 seek 大 payload 只把名称字节计入 bytes_read") {
    constexpr std::uint32_t kPayload = 70000;
    auto b = wasm_header(1);
    b.push_back(1);
    b.insert(b.end(), {0xF0, 0xA2, 0x04});
    b.resize(b.size() + kPayload, 0x5A);
    append_section(b, 0, {0x01, 'A', 0x5A, 0x5A, 0x5A, 0x5A, 0x5A, 0x5A, 0x5A, 0x5A, 0x5A, 0x5A});
    append_section(b, 1, {});
    REQUIRE(b.size() == 70028);

    auto direct = as_stream(b);
    const auto listed = list_wasm_sections(direct, b.size(), kPrefixLimit, true);
    REQUIRE(listed.sections.size() == 3);
    CHECK(listed.sections[0].id == 1);
    CHECK_FALSE(listed.sections[0].has_name);
    CHECK(listed.sections[1].id == 0);
    CHECK(listed.sections[1].offset == 70012);
    REQUIRE(listed.sections[1].name);
    CHECK(*listed.sections[1].name == "A");
    CHECK(listed.sections[2].id == 1);
    CHECK(listed.sections[2].offset == 70026);
    CHECK_FALSE(listed.sections[2].has_name);
    CHECK(listed.extra_bytes_read == 6);

    auto in = as_stream(b);
    headx::core::InspectFlags flags;
    flags.list_wasm_sections = true;
    flags.wasm_custom_names = true;
    const auto report = inspect_stream(in, "named.wasm", b.size(), std::nullopt, true, flags);
    REQUIRE(report.bytes_read);
    CHECK(*report.bytes_read == static_cast<std::uint64_t>(kPrefixLimit) + 6);
    CHECK(*report.bytes_read < kPayload);
}

TEST_CASE("stdin 前缀内的自定义节名称可读，跨出前缀的节不列入") {
    std::vector<unsigned char> prefix(kPrefixLimit, 0);
    prefix[0] = 0x00;
    prefix[1] = 0x61;
    prefix[2] = 0x73;
    prefix[3] = 0x6d;
    prefix[4] = 1;
    prefix[8] = 0;
    prefix[9] = 0xF4;
    prefix[10] = 0xFF;
    prefix[11] = 0x03;
    prefix[12] = 0x01;
    prefix[13] = 'Z';
    const auto fit = list_wasm_sections(prefix, true);
    REQUIRE(fit.sections.size() == 1);
    CHECK(fit.sections[0].id == 0);
    CHECK(fit.sections[0].offset == 8);
    CHECK(fit.sections[0].size == 65524);
    REQUIRE(fit.sections[0].name);
    CHECK(*fit.sections[0].name == "Z");

    auto short_one = prefix;
    short_one.pop_back();
    CHECK(list_wasm_sections(short_one, true).sections.empty());

    std::vector<unsigned char> longer = prefix;
    longer.push_back(1);
    longer.push_back(0);
    auto in = as_stream(longer);
    headx::core::InspectFlags flags;
    flags.list_wasm_sections = true;
    flags.wasm_custom_names = true;
    const auto report = inspect_stream(in, "-", std::nullopt, std::nullopt, false, flags);
    REQUIRE(report.wasm);
    REQUIRE(report.wasm->sections);
    REQUIRE(report.wasm->sections->size() == 1);
    REQUIRE(report.wasm->sections->front().name);
    CHECK(*report.wasm->sections->front().name == "Z");
    CHECK(report.bytes_read == static_cast<std::uint64_t>(kPrefixLimit));
}

TEST_CASE("非 wasm 与非 version=1 在开启名称时不新增字段") {
    const std::vector<unsigned char> text{'h', 'i'};
    auto text_in = as_stream(text);
    headx::core::InspectFlags flags;
    flags.list_wasm_sections = true;
    flags.wasm_custom_names = true;
    const auto text_report = inspect_stream(text_in, "a.txt", text.size(), std::nullopt, true, flags);
    CHECK(text_report.kind == "text");
    CHECK_FALSE(text_report.wasm);

    auto v2 = wasm_header(2);
    append_section(v2, 0, {0x01, 'A'});
    auto v2_in = as_stream(v2);
    const auto v2_report = inspect_stream(v2_in, "v2.wasm", v2.size(), std::nullopt, true, flags);
    REQUIRE(v2_report.wasm);
    REQUIRE(v2_report.wasm->sections);
    CHECK(v2_report.wasm->sections->empty());
}
