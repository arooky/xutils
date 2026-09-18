#include "core/pe_deep.hpp"
#include "core/sniff.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <filesystem>
#include <fstream>
#include <sstream>
#include <string>
#include <string_view>
#include <system_error>
#include <vector>

using headx::core::inspect_stream;
using headx::core::list_pe_deep;
using headx::core::sniff_prefix;

namespace {

void put_le16(std::vector<unsigned char>& b, std::size_t off, std::uint16_t v) {
    b[off] = static_cast<unsigned char>(v & 0xff);
    b[off + 1] = static_cast<unsigned char>((v >> 8) & 0xff);
}

void put_le32(std::vector<unsigned char>& b, std::size_t off, std::uint32_t v) {
    b[off] = static_cast<unsigned char>(v & 0xff);
    b[off + 1] = static_cast<unsigned char>((v >> 8) & 0xff);
    b[off + 2] = static_cast<unsigned char>((v >> 16) & 0xff);
    b[off + 3] = static_cast<unsigned char>((v >> 24) & 0xff);
}

// 最小 PE32：1 个 .text 节 + 1 个 KERNEL32.dll 导入。
std::vector<unsigned char> make_minimal_pe32() {
    std::vector<unsigned char> b(0x400, 0);
    b[0] = 'M';
    b[1] = 'Z';
    put_le32(b, 0x3c, 0x40);

    b[0x40] = 'P';
    b[0x41] = 'E';
    put_le16(b, 0x44, 0x014c);  // i386
    put_le16(b, 0x46, 1);       // NumberOfSections
    put_le16(b, 0x54, 0x70);    // SizeOfOptionalHeader：96 + 2*8

    constexpr std::size_t kOpt = 0x58;
    put_le16(b, kOpt, 0x10b);  // PE32
    put_le32(b, kOpt + 92, 2);  // NumberOfRvaAndSizes
    put_le32(b, kOpt + 96 + 8, 0x1000);  // Import RVA
    put_le32(b, kOpt + 96 + 12, 40);     // Import Size

    constexpr std::size_t kSect = 0xc8;
    b[kSect + 0] = '.';
    b[kSect + 1] = 't';
    b[kSect + 2] = 'e';
    b[kSect + 3] = 'x';
    b[kSect + 4] = 't';
    put_le32(b, kSect + 8, 0x100);   // VirtualSize
    put_le32(b, kSect + 12, 0x1000);  // VirtualAddress
    put_le32(b, kSect + 16, 0x200);   // SizeOfRawData
    put_le32(b, kSect + 20, 0x200);   // PointerToRawData

    // 导入描述符在节 raw 0x200；DLL 名紧跟两个描述符
    put_le32(b, 0x200 + 12, 0x1028);  // Name RVA
    constexpr std::string_view kDll = "KERNEL32.dll";
    for (std::size_t i = 0; i < kDll.size(); ++i) {
        b[0x228 + i] = static_cast<unsigned char>(kDll[i]);
    }
    return b;
}

}  // namespace

TEST_CASE("合成 PE32 一节 + 一个 DLL") {
    const auto bytes = make_minimal_pe32();
    const auto listed = list_pe_deep(bytes);
    REQUIRE(listed.sections.size() == 1);
    CHECK(listed.sections[0].name == ".text");
    CHECK(listed.sections[0].virtual_size == 0x100);
    CHECK(listed.sections[0].raw_size == 0x200);
    REQUIRE(listed.imports.size() == 1);
    CHECK(listed.imports[0] == "KERNEL32.dll");
    CHECK(listed.extra_bytes_read == 0);
}

TEST_CASE("截断导入表 → imports 空、节仍列出") {
    auto bytes = make_minimal_pe32();
    bytes.resize(0x200);  // 切掉节 raw（导入描述符所在）
    const auto listed = list_pe_deep(bytes);
    REQUIRE(listed.sections.size() == 1);
    CHECK(listed.sections[0].name == ".text");
    CHECK(listed.imports.empty());
}

TEST_CASE("嗅探合成 PE32 为 pe / i386") {
    const auto bytes = make_minimal_pe32();
    const auto r = sniff_prefix("t.exe", bytes, static_cast<std::uint64_t>(bytes.size()), std::nullopt);
    CHECK(r.kind == "pe");
    REQUIRE(r.pe);
    CHECK(r.pe->machine == "i386");
    CHECK(r.pe->pe_format == "pe32");
    CHECK_FALSE(r.pe->sections.has_value());
    CHECK_FALSE(r.pe->imports.has_value());
}

TEST_CASE("inspect_stream --pe 列出节与 DLL；stdin 不可 seek") {
    const auto bytes = make_minimal_pe32();
    const std::string payload(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    std::istringstream in(payload, std::ios::binary);
    headx::core::InspectFlags flags;
    flags.list_pe_deep = true;
    const auto r = inspect_stream(in, "-", std::nullopt, std::nullopt, false, flags);
    CHECK(r.kind == "pe");
    REQUIRE(r.pe);
    REQUIRE(r.pe->sections.has_value());
    REQUIRE(r.pe->imports.has_value());
    CHECK(r.pe->sections->size() == 1);
    CHECK((*r.pe->sections)[0].name == ".text");
    CHECK(r.pe->imports->size() == 1);
    CHECK((*r.pe->imports)[0] == "KERNEL32.dll");
}

TEST_CASE("可 seek 临时文件 --pe 列出节与 DLL") {
    const auto bytes = make_minimal_pe32();
    const auto tmp = std::filesystem::temp_directory_path() / "headx-v04-pe32.bin";
    {
        std::ofstream out(tmp, std::ios::binary | std::ios::trunc);
        REQUIRE(out.good());
        out.write(reinterpret_cast<const char*>(bytes.data()), static_cast<std::streamsize>(bytes.size()));
        REQUIRE(out.good());
    }
    std::ifstream in(tmp, std::ios::binary);
    REQUIRE(in.good());
    headx::core::InspectFlags flags;
    flags.list_pe_deep = true;
    const auto r = inspect_stream(in, tmp.string(), static_cast<std::uint64_t>(bytes.size()), std::nullopt, true,
                                  flags);
    CHECK(r.kind == "pe");
    REQUIRE(r.pe);
    REQUIRE(r.pe->sections.has_value());
    REQUIRE(r.pe->imports.has_value());
    CHECK(r.pe->sections->size() == 1);
    CHECK((*r.pe->sections)[0].name == ".text");
    CHECK((*r.pe->sections)[0].virtual_size == 0x100);
    CHECK((*r.pe->sections)[0].raw_size == 0x200);
    CHECK(r.pe->imports->size() == 1);
    CHECK((*r.pe->imports)[0] == "KERNEL32.dll");
    std::error_code ec;
    std::filesystem::remove(tmp, ec);
}
