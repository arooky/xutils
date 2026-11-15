#include "core/pe_deep.hpp"
#include "core/sniff.hpp"
#include "output/envelope.hpp"

#include <doctest/doctest.h>

#include <algorithm>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <istream>
#include <sstream>
#include <streambuf>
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

// 节 VA 贴着 uint32 上界，span 相加会回绕。DLL 名 RVA 落在真实区间内。
std::vector<unsigned char> make_pe32_rva_upper() {
    auto b = make_minimal_pe32();
    put_le16(b, 0x46, 2);  // NumberOfSections

    constexpr std::size_t kSect2 = 0xf0;
    b[kSect2 + 0] = '.';
    b[kSect2 + 1] = 'r';
    b[kSect2 + 2] = 'd';
    b[kSect2 + 3] = 'a';
    b[kSect2 + 4] = 't';
    b[kSect2 + 5] = 'a';
    put_le32(b, kSect2 + 8, 0x20);          // VirtualSize；与 VA 相加在 uint32 上回绕
    put_le32(b, kSect2 + 12, 0xFFFFFFF0u);  // VirtualAddress
    put_le32(b, kSect2 + 16, 0x20);         // SizeOfRawData
    put_le32(b, kSect2 + 20, 0x300);        // PointerToRawData

    // 名称 RVA = VA + 15 = UINT32_MAX，文件偏移 = 0x300 + 15。
    put_le32(b, 0x200 + 12, 0xFFFFFFFFu);
    constexpr std::string_view kDll = "KERNEL32.dll";
    for (std::size_t i = 0; i < kDll.size(); ++i) {
        b[0x30F + i] = static_cast<unsigned char>(kDll[i]);
    }
    return b;
}

// 逻辑上 e_lfanew 很远，空洞字节不落在测试缓冲里；xsgetn 统计实际拷贝量。
class FarPeBuf : public std::streambuf {
public:
    FarPeBuf(std::uint32_t lfanew, std::vector<unsigned char> dos, std::vector<unsigned char> pe)
        : lfanew_(lfanew), dos_(std::move(dos)), pe_(std::move(pe)) {}

    std::uint64_t copied() const { return copied_; }
    std::uint64_t size() const { return static_cast<std::uint64_t>(lfanew_) + pe_.size(); }

protected:
    std::streamsize xsgetn(char* s, std::streamsize n) override {
        if (n <= 0 || pos_ >= size()) {
            return 0;
        }
        auto want = static_cast<std::uint64_t>(n);
        const auto remain = size() - pos_;
        if (want > remain) {
            want = remain;
        }
        for (std::uint64_t i = 0; i < want; ++i) {
            s[i] = static_cast<char>(byte_at(pos_ + i));
        }
        pos_ += want;
        copied_ += want;
        setg(nullptr, nullptr, nullptr);
        return static_cast<std::streamsize>(want);
    }

    pos_type seekoff(off_type off, std::ios_base::seekdir way, std::ios_base::openmode which) override {
        if ((which & std::ios_base::in) == 0) {
            return pos_type(off_type(-1));
        }
        std::int64_t base = 0;
        if (way == std::ios_base::beg) {
            base = 0;
        } else if (way == std::ios_base::cur) {
            base = static_cast<std::int64_t>(pos_);
        } else if (way == std::ios_base::end) {
            base = static_cast<std::int64_t>(size());
        } else {
            return pos_type(off_type(-1));
        }
        const auto next = base + static_cast<std::int64_t>(off);
        if (next < 0 || static_cast<std::uint64_t>(next) > size()) {
            return pos_type(off_type(-1));
        }
        pos_ = static_cast<std::uint64_t>(next);
        setg(nullptr, nullptr, nullptr);
        return pos_type(static_cast<off_type>(pos_));
    }

    pos_type seekpos(pos_type pos, std::ios_base::openmode which) override {
        return seekoff(static_cast<off_type>(pos), std::ios_base::beg, which);
    }

private:
    unsigned char byte_at(std::uint64_t i) const {
        if (i < dos_.size()) {
            return dos_[static_cast<std::size_t>(i)];
        }
        if (i >= lfanew_ && i < static_cast<std::uint64_t>(lfanew_) + pe_.size()) {
            return pe_[static_cast<std::size_t>(i - lfanew_)];
        }
        return 0;
    }

    std::uint32_t lfanew_ = 0;
    std::vector<unsigned char> dos_;
    std::vector<unsigned char> pe_;
    std::uint64_t pos_ = 0;
    std::uint64_t copied_ = 0;
};

class FarPeIn : public std::istream {
public:
    FarPeIn(std::uint32_t lfanew, std::vector<unsigned char> dos, std::vector<unsigned char> pe)
        : std::istream(nullptr), buf_(lfanew, std::move(dos), std::move(pe)) {
        rdbuf(&buf_);
    }

    std::uint64_t copied() const { return buf_.copied(); }
    std::uint64_t size() const { return buf_.size(); }

private:
    FarPeBuf buf_;
};

std::vector<unsigned char> pe_header_x64() {
    constexpr std::size_t kPeHeaderSize = 4 + 20 + 0x46;
    std::vector<unsigned char> pe(kPeHeaderSize, 0);
    pe[0] = 'P';
    pe[1] = 'E';
    pe[4] = 0x64;
    pe[5] = 0x86;
    pe[4 + 16] = 0x46;
    pe[4 + 20] = 0x0b;
    pe[4 + 21] = 0x02;
    pe[4 + 20 + 0x44] = 3;
    return pe;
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

TEST_CASE("e_lfanew=UINT32_MAX 的小型 MZ 不按偏移分配") {
    std::vector<unsigned char> bytes(0x80, 0);
    bytes[0] = 'M';
    bytes[1] = 'Z';
    put_le32(bytes, 0x3c, 0xFFFFFFFFu);
    const std::string payload(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    std::istringstream in(payload, std::ios::binary);
    const auto r = inspect_stream(in, "tiny-mz.bin", static_cast<std::uint64_t>(bytes.size()), std::nullopt, true);
    CHECK(r.ok);
    CHECK(r.kind == "unknown");
    REQUIRE(r.bytes_read.has_value());
    CHECK(*r.bytes_read == bytes.size());
}

TEST_CASE("e_lfanew=UINT32_MAX 且未给文件大小时先测量再拒绝") {
    std::vector<unsigned char> bytes(0x80, 0);
    bytes[0] = 'M';
    bytes[1] = 'Z';
    put_le32(bytes, 0x3c, 0xFFFFFFFFu);
    const std::string payload(reinterpret_cast<const char*>(bytes.data()), bytes.size());
    std::istringstream in(payload, std::ios::binary);
    const auto r = inspect_stream(in, "tiny-mz.bin", std::nullopt, std::nullopt, true);
    CHECK(r.ok);
    CHECK(r.kind == "unknown");
    REQUIRE(r.bytes_read.has_value());
    CHECK(*r.bytes_read == bytes.size());
}

TEST_CASE("合法远 e_lfanew 只 seek 并读取 PE 头") {
    constexpr std::uint32_t kLfanew = 0x20000;
    constexpr std::size_t kPrefix = 64 * 1024;
    auto dos = std::vector<unsigned char>(0x40, 0);
    dos[0] = 'M';
    dos[1] = 'Z';
    put_le32(dos, 0x3c, kLfanew);
    const auto pe = pe_header_x64();
    FarPeIn in(kLfanew, dos, pe);
    const auto r = inspect_stream(in, "far-pe.bin", in.size(), std::nullopt, true);
    CHECK(r.ok);
    CHECK(r.kind == "pe");
    REQUIRE(r.pe);
    CHECK(r.pe->machine == "x64");
    CHECK(r.pe->pe_format == "pe32+");
    REQUIRE(r.pe->subsystem.has_value());
    CHECK(*r.pe->subsystem == 3);
    REQUIRE(r.bytes_read.has_value());
    CHECK(*r.bytes_read == static_cast<std::uint64_t>(kPrefix) + pe.size());
    CHECK(*r.bytes_read != static_cast<std::uint64_t>(kLfanew) + pe.size());
    CHECK(in.copied() == kPrefix + pe.size());
}

TEST_CASE("--hex 远偏移 PE 展示原始缓冲且不增加读取") {
    constexpr std::uint32_t kLfanew = 0x20000;
    constexpr std::size_t kPrefix = 64 * 1024;
    auto dos = std::vector<unsigned char>(0x40, 0);
    dos[0] = 'M';
    dos[1] = 'Z';
    put_le32(dos, 0x3c, kLfanew);
    const auto pe = pe_header_x64();

    FarPeIn plain_in(kLfanew, dos, pe);
    const auto plain = inspect_stream(plain_in, "far-pe.bin", plain_in.size(), std::nullopt, true);
    headx::core::InspectFlags hex_only;
    hex_only.hex_bytes = 128;
    FarPeIn hex_in(kLfanew, dos, pe);
    const auto hexed = inspect_stream(hex_in, "far-pe.bin", hex_in.size(), std::nullopt, true, hex_only);
    CHECK(plain.kind == "pe");
    CHECK(hexed.kind == plain.kind);
    CHECK(hexed.bytes_read == plain.bytes_read);
    CHECK(*plain.bytes_read == static_cast<std::uint64_t>(kPrefix) + pe.size());
    CHECK(hex_in.copied() == plain_in.copied());
    CHECK(plain_in.copied() == kPrefix + pe.size());
    CHECK_FALSE(plain.hex.has_value());
    REQUIRE(hexed.hex);
    CHECK(hexed.hex->size() == 256);
    CHECK(hexed.hex->substr(0, 4) == "4d5a");
    CHECK(hexed.hex->substr(0x3c * 2, 8) == "00000200");
    CHECK(hexed.hex->substr(0x3c * 2, 8) != "40000000");

    headx::core::InspectFlags deep;
    deep.list_pe_deep = true;
    FarPeIn deep_in(kLfanew, dos, pe);
    const auto deep_base = inspect_stream(deep_in, "far-pe.bin", deep_in.size(), std::nullopt, true, deep);
    headx::core::InspectFlags deep_hex = deep;
    deep_hex.hex_bytes = 64;
    FarPeIn deep_hex_in(kLfanew, dos, pe);
    const auto deep_hexed = inspect_stream(deep_hex_in, "far-pe.bin", deep_hex_in.size(), std::nullopt, true, deep_hex);
    CHECK(deep_hexed.kind == deep_base.kind);
    CHECK(deep_hexed.bytes_read == deep_base.bytes_read);
    CHECK(deep_hex_in.copied() == deep_in.copied());
    REQUIRE(deep_hexed.hex);
    CHECK(deep_hexed.hex->substr(0x3c * 2, 8) == "00000200");
}

TEST_CASE("RVA 上界落在会回绕的节区间内仍能映射 DLL 名") {
    const auto bytes = make_pe32_rva_upper();
    const auto listed = list_pe_deep(bytes);
    REQUIRE(listed.sections.size() == 2);
    CHECK(listed.sections[1].name == ".rdata");
    REQUIRE(listed.imports.size() == 1);
    CHECK(listed.imports[0] == "KERNEL32.dll");
}

TEST_CASE("回绕后的低地址 RVA 不算进高位节") {
    auto bytes = make_pe32_rva_upper();
    put_le32(bytes, 0x200 + 12, 0x10);
    const auto listed = list_pe_deep(bytes);
    CHECK(listed.sections.size() == 2);
    CHECK(listed.imports.empty());
}

namespace {

std::vector<unsigned char> pe_link_fixture(bool plus = false) {
    std::vector<unsigned char> b(0x2000, 0);
    b[0] = 'M'; b[1] = 'Z';
    put_le32(b, 0x3c, 0x40);
    b[0x40] = 'P'; b[0x41] = 'E';
    put_le16(b, 0x44, plus ? 0x8664 : 0x14c);
    put_le16(b, 0x46, 1);
    put_le16(b, 0x54, plus ? 0xf0 : 0xe0);
    put_le16(b, 0x58, plus ? 0x20b : 0x10b);
    put_le32(b, 0x58 + (plus ? 24 : 28), 0x400000);
    const auto dd = 0x58 + (plus ? 112 : 96);
    put_le32(b, dd - 4, 16);
    put_le32(b, dd, 0x1100); put_le32(b, dd + 4, 40);
    put_le32(b, dd + 13 * 8, 0x1000); put_le32(b, dd + 13 * 8 + 4, 96);
    const auto sec = 0x58 + (plus ? 0xf0 : 0xe0);
    put_le32(b, sec + 8, 0x1000000); put_le32(b, sec + 12, 0x1000);
    put_le32(b, sec + 16, 0x1000000); put_le32(b, sec + 20, 0x200);
    put_le32(b, 0x200, 1); put_le32(b, 0x204, 0x1200);
    put_le32(b, 0x224, 0x401200);
    put_le32(b, 0x30c, 0x1240); put_le32(b, 0x310, 1);
    put_le32(b, 0x314, 3); put_le32(b, 0x318, 2); put_le32(b, 0x320, 0x1180);
    put_le32(b, 0x380, 0x1220); put_le32(b, 0x384, 0xffffffffu);
    const std::string_view delay = "DELAY.dll", alpha = "Alpha", module = "sample.dll";
    std::copy(delay.begin(), delay.end(), b.begin() + 0x400);
    std::copy(alpha.begin(), alpha.end(), b.begin() + 0x420);
    std::copy(module.begin(), module.end(), b.begin() + 0x440);
    return b;
}

std::string pe_payload(const std::vector<unsigned char>& b) {
    return std::string(reinterpret_cast<const char*>(b.data()), b.size());
}

}  // namespace

TEST_CASE("PE links PE32 与 PE32+ 的 RVA/VA、摘要及名称表顺序") {
    for (const bool plus : {false, true}) {
        auto b = pe_link_fixture(plus);
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.delay_imports.size() == 2);
        CHECK(r.delay_imports[0] == "DELAY.dll");
        CHECK(r.delay_imports[1] == "DELAY.dll");
        REQUIRE(r.exports);
        CHECK(r.exports->name == "sample.dll");
        CHECK(r.exports->ordinal_base == 1);
        CHECK(r.exports->function_count == 3);
        CHECK(r.exports->name_count == 2);
        REQUIRE(r.exports->names.size() == 2);
        CHECK(r.exports->names[0] == "Alpha");
        CHECK_FALSE(r.exports->names[1]);
        CHECK(r.extra_bytes_read == 0);
        std::istringstream in(pe_payload(b), std::ios::binary);
        const auto seeked = headx::core::list_pe_links(in, b, b.size());
        CHECK(seeked.delay_imports == r.delay_imports);
        CHECK(seeked.exports->names == r.exports->names);
    }
}

TEST_CASE("PE links VA 下溢与 PE32+ 高 ImageBase 不丢描述符") {
    for (const bool plus : {false, true}) {
        auto b = pe_link_fixture(plus);
        put_le32(b, 0x224, 1);
        if (plus) { put_le32(b, 0x58 + 28, 1); }
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.delay_imports.size() == 2);
        CHECK_FALSE(r.delay_imports[1]);
    }
}

TEST_CASE("PE links 缺目录、零 size、零 DllName 与目录内截断") {
    auto b = pe_link_fixture();
    SUBCASE("缺少目录") {
        put_le32(b, 0x58 + 92, 0);
        const auto r = headx::core::list_pe_links(b);
        CHECK(r.delay_imports.empty()); CHECK_FALSE(r.exports);
    }
    SUBCASE("NumberOfRvaAndSizes 小于 14") {
        put_le32(b, 0x58 + 92, 13);
        CHECK(headx::core::list_pe_links(b).delay_imports.empty());
    }
    SUBCASE("零 size") {
        put_le32(b, 0x58 + 96 + 13 * 8 + 4, 0);
        put_le32(b, 0x58 + 96 + 4, 0);
        const auto r = headx::core::list_pe_links(b);
        CHECK(r.delay_imports.empty()); CHECK_FALSE(r.exports);
    }
    SUBCASE("第二个描述符仅 Name 为零") {
        put_le32(b, 0x220, 1); put_le32(b, 0x224, 0);
        CHECK(headx::core::list_pe_links(b).delay_imports.size() == 1);
    }
    SUBCASE("目录只能容纳一个完整描述符") {
        put_le32(b, 0x58 + 96 + 13 * 8 + 4, 63);
        CHECK(headx::core::list_pe_links(b).delay_imports.size() == 1);
    }
    SUBCASE("文件截断") {
        b.resize(0x23f);
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.delay_imports.size() == 1);
        CHECK_FALSE(r.delay_imports[0]);
        REQUIRE(r.exports); CHECK_FALSE(r.exports->name_count);
    }
}

TEST_CASE("PE links 部分导出摘要、不可映射与截断名称表") {
    auto b = pe_link_fixture();
    SUBCASE("目录声明只有 23 字节") {
        put_le32(b, 0x58 + 96 + 4, 23);
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.exports);
        CHECK(r.exports->name == "sample.dll"); CHECK(r.exports->ordinal_base == 1);
        CHECK_FALSE(r.exports->function_count); CHECK_FALSE(r.exports->name_count);
        CHECK(r.exports->names.empty());
    }
    SUBCASE("仅 delay 目录") {
        put_le32(b, 0x58 + 96 + 4, 0);
        const auto r = headx::core::list_pe_links(b);
        CHECK(r.delay_imports.size() == 2); CHECK_FALSE(r.exports);
    }
    SUBCASE("仅导出目录") {
        put_le32(b, 0x58 + 96 + 13 * 8 + 4, 0);
        const auto r = headx::core::list_pe_links(b);
        CHECK(r.delay_imports.empty()); REQUIRE(r.exports); CHECK(r.exports->names.size() == 2);
    }
    SUBCASE("不跟随函数地址或名称序号表") {
        put_le32(b, 0x31c, 0xffffffffu); put_le32(b, 0x324, 0xffffffffu);
        put_le32(b, 0x58 + 96 + 4, 0xffffffffu);
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.exports); CHECK(r.exports->names[0] == "Alpha"); CHECK(r.extra_bytes_read == 0);
    }
    SUBCASE("导出目录不可映射") {
        put_le32(b, 0x58 + 96, 0xffffffffu);
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.exports); CHECK_FALSE(r.exports->ordinal_base); CHECK(r.exports->names.empty());
    }
    SUBCASE("仅序号导出") {
        put_le32(b, 0x318, 0);
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.exports); CHECK(r.exports->function_count == 3); CHECK(r.exports->names.empty());
    }
    SUBCASE("只保留完整名称 RVA") {
        b.resize(0x386);
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.exports); REQUIRE(r.exports->names.size() == 1); CHECK_FALSE(r.exports->names[0]);
        CHECK(r.exports->name_count == 2);
    }
}

TEST_CASE("PE links 名称严格 UTF-8 与 4096 字节 NUL 边界") {
    const std::vector<std::string> invalid = {std::string("\xc0\xaf", 2), std::string("\xed\xa0\x80", 3),
        std::string("\xf4\x90\x80\x80", 4), std::string("\xe2\x82", 2), std::string("\x80", 1)};
    for (const auto& text : invalid) {
        auto b = pe_link_fixture();
        std::fill(b.begin() + 0x400, b.end(), 0);
        std::copy(text.begin(), text.end(), b.begin() + 0x400);
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.delay_imports.size() == 2); CHECK_FALSE(r.delay_imports[0]);
    }
    for (const std::size_t length : {0u, 4096u, 4097u}) {
        auto b = pe_link_fixture();
        std::fill(b.begin() + 0x400, b.end(), 0);
        std::fill_n(b.begin() + 0x400, length, 'A');
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.delay_imports.size() == 2);
        if (length <= 4096) { REQUIRE(r.delay_imports[0]); CHECK(r.delay_imports[0]->size() == length); }
        else { CHECK_FALSE(r.delay_imports[0]); }
    }
    auto b = pe_link_fixture();
    const std::string valid = "\xe4\xb8\xad\xf0\x9f\x98\x80";
    std::fill(b.begin() + 0x400, b.begin() + 0x420, 0);
    std::copy(valid.begin(), valid.end(), b.begin() + 0x400);
    CHECK(headx::core::list_pe_links(b).delay_imports[0] == valid);
}

TEST_CASE("PE links 失败扫描共享 1 MiB 预算并计入实际读取") {
    auto b = pe_link_fixture(); b.resize(0x23000, 0);
    put_le32(b, 0x58 + 96 + 13 * 8, 0x1300);
    put_le32(b, 0x58 + 96 + 13 * 8 + 4, 260 * 32);
    for (std::size_t i = 0; i < 260; ++i) {
        put_le32(b, 0x500 + i * 32, 1); put_le32(b, 0x504 + i * 32, 0x20e00);
    }
    std::fill_n(b.begin() + 0x20000, 4097, 'A');
    std::istringstream in(pe_payload(b), std::ios::binary);
    const auto r = headx::core::list_pe_links(in, std::span(b).first(65536), b.size());
    REQUIRE(r.delay_imports.size() == 260);
    CHECK(std::all_of(r.delay_imports.begin(), r.delay_imports.end(), [](const auto& n) { return !n; }));
    REQUIRE(r.exports); CHECK_FALSE(r.exports->name); CHECK_FALSE(r.exports->names[0]);
    CHECK(r.extra_bytes_read == headx::core::kPeLinkNameBudget);
}

TEST_CASE("PE links 100000 描述符与导出名称上限") {
    auto b = pe_link_fixture(); b.resize(0x400000, 0);
    SUBCASE("delay") {
        put_le32(b, 0x58 + 96 + 13 * 8 + 4, 100001 * 32);
        for (std::size_t i = 0; i < 100001; ++i) {
            put_le32(b, 0x200 + i * 32, 1); put_le32(b, 0x204 + i * 32, 0xffffffffu);
        }
        CHECK(headx::core::list_pe_links(b).delay_imports.size() == 100000);
    }
    SUBCASE("exports") {
        put_le32(b, 0x318, 100001); put_le32(b, 0x320, 0x2000);
        const auto r = headx::core::list_pe_links(b);
        REQUIRE(r.exports); CHECK(r.exports->name_count == 100001); CHECK(r.exports->names.size() == 100000);
    }
}

TEST_CASE("PE links stdin 不读取 64 KiB 前缀外名称，文件只 seek 名称") {
    auto b = pe_link_fixture(); b.resize(0x12000, 0);
    put_le32(b, 0x204, 0x10e00);
    std::copy_n("OUT.dll", 8, b.begin() + 0x10000);
    headx::core::InspectFlags flags; flags.list_pe_links = true;
    std::istringstream input(pe_payload(b), std::ios::binary);
    const auto stdin_report = inspect_stream(input, "-", std::nullopt, std::nullopt, false, flags);
    CHECK(stdin_report.ok); REQUIRE(stdin_report.pe); REQUIRE(stdin_report.pe->delay_imports);
    CHECK_FALSE((*stdin_report.pe->delay_imports)[0]); CHECK(stdin_report.bytes_read == 65536);
    CHECK(input.tellg() == std::streampos(65536));
    std::istringstream file(pe_payload(b), std::ios::binary);
    const auto file_report = inspect_stream(file, "synthetic", b.size(), std::nullopt, true, flags);
    REQUIRE(file_report.pe); CHECK((*file_report.pe->delay_imports)[0] == "OUT.dll");
    CHECK(file_report.bytes_read == 65536 + 4097);
}

TEST_CASE("PE links 人类轨不截断 100000 名且转义控制字节") {
    headx::output::FileReport f;
    f.ok = true; f.path = "synthetic"; f.kind = "pe";
    f.pe.emplace(); f.pe->machine = "i386"; f.pe->pe_format = "pe32";
    f.pe->delay_imports.emplace(); f.pe->delay_imports->push_back(std::string("A\n\x1b\"\\"));
    f.pe->exports.emplace(); f.pe->exports->name_count = 100000;
    f.pe->exports->names.assign(100000, std::string("entry"));
    f.pe->exports->names.back() = "last";
    headx::output::InspectReport report; report.files.push_back(std::move(f));
    headx::output::RenderOptions opts; opts.no_color = true;
    std::ostringstream out, err;
    headx::output::write_inspect(out, err, report, opts);
    const auto text = out.str();
    CHECK(text.find("  \"A\\n\\x1b\\\"\\\\\"\n") != std::string::npos);
    CHECK(text.find("  \"last\"\n") != std::string::npos);
    CHECK(static_cast<std::size_t>(std::count(text.begin(), text.end(), '\n')) >= 100000);
    CHECK(err.str().empty());
}

TEST_CASE("PE links 失败的部分名称读取计入 bytes_read") {
    auto b = pe_link_fixture(); b.resize(0x403);
    b[0x400] = 'A'; b[0x401] = 'B'; b[0x402] = 'C';
    std::istringstream in(pe_payload(b), std::ios::binary);
    const auto r = headx::core::list_pe_links(in, std::span(b).first(0x400), 0x2000);
    REQUIRE(r.delay_imports.size() == 2);
    CHECK_FALSE(r.delay_imports[0]); CHECK_FALSE(r.delay_imports[1]);
    CHECK(r.extra_bytes_read == 6);
}

TEST_CASE("PE links 高位 RVA 不回绕与远 PE 头不使用 compact 前缀") {
    auto b = pe_link_fixture();
    put_le16(b, 0x46, 2);
    const std::size_t sec = 0x160;
    put_le32(b, sec + 8, 32); put_le32(b, sec + 12, 0xfffffff0u);
    put_le32(b, sec + 16, 32); put_le32(b, sec + 20, 0x500);
    put_le32(b, 0x204, 0xffffffffu); b[0x50f] = 'X';
    CHECK(headx::core::list_pe_links(b).delay_imports[0] == "X");
    put_le32(b, 0x204, 0x10);
    CHECK_FALSE(headx::core::list_pe_links(b).delay_imports[0]);
    b = pe_link_fixture();
    const std::uint32_t far = 0xffffff00u;
    auto dos = b;
    put_le32(dos, 0x3c, far);
    std::vector<unsigned char> hdr(b.begin() + 0x40, b.begin() + 0x200);
    FarPeIn in(far, dos, hdr);
    headx::core::InspectFlags flags; flags.list_pe_links = true; flags.hex_bytes = 64;
    const auto r = inspect_stream(in, "far", in.size(), std::nullopt, true, flags);
    CHECK(r.ok); REQUIRE(r.pe); REQUIRE(r.pe->exports);
    CHECK(r.pe->exports->name == "sample.dll");
    CHECK(r.bytes_read == in.copied());
    CHECK(*r.bytes_read < 100000); CHECK(r.hex->substr(120, 8) == "00ffffff");
}
