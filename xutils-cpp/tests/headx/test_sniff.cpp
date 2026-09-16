#include "core/sniff.hpp"

#include <doctest/doctest.h>

#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

using headx::core::sniff_prefix;
using headx::output::FileReport;

namespace {

std::vector<unsigned char> bytes(std::initializer_list<unsigned char> xs) {
    return {xs};
}

std::vector<unsigned char> from_text(std::string_view s) {
    return {s.begin(), s.end()};
}

FileReport sniff(const std::vector<unsigned char>& b) {
    return sniff_prefix("t.bin", b, static_cast<std::uint64_t>(b.size()), std::nullopt);
}

}  // namespace

TEST_CASE("空缓冲 → empty") {
    const auto r = sniff({});
    CHECK(r.kind == "empty");
    CHECK(r.magic == "");
}

TEST_CASE("PNG 签名 + IHDR 宽高") {
    std::vector<unsigned char> png = {
        0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a, 0x00, 0x00, 0x00, 0x0d, 'I',  'H',  'D',  'R',
        0x00, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00, 0x03, 0x08, 0x02, 0x00, 0x00, 0x00,
    };
    const auto r = sniff(png);
    CHECK(r.kind == "png");
    REQUIRE(r.png);
    CHECK(r.png->width == 2);
    CHECK(r.png->height == 3);
    CHECK(r.png->bit_depth == 8);
    CHECK(r.png->color_type == 2);
}

TEST_CASE("MZ + PE32+ x64") {
    std::vector<unsigned char> pe(0x80 + 4 + 20 + 0x46, 0);
    pe[0] = 'M';
    pe[1] = 'Z';
    pe[0x3c] = 0x80;
    pe[0x80] = 'P';
    pe[0x81] = 'E';
    pe[0x82] = 0;
    pe[0x83] = 0;
    pe[0x84] = 0x64;
    pe[0x85] = 0x86;  // machine
    pe[0x84 + 16] = 0x46;
    pe[0x84 + 17] = 0;  // SizeOfOptionalHeader
    pe[0x84 + 20] = 0x0b;
    pe[0x84 + 21] = 0x02;  // PE32+
    pe[0x84 + 20 + 0x44] = 3;
    pe[0x84 + 20 + 0x45] = 0;  // IMAGE_SUBSYSTEM_CONSOLE
    const auto r = sniff(pe);
    CHECK(r.kind == "pe");
    REQUIRE(r.pe);
    CHECK(r.pe->machine == "x64");
    CHECK(r.pe->pe_format == "pe32+");
    CHECK(r.pe->subsystem == 3);
}

TEST_CASE("ELF 64-bit LE ET_EXEC") {
    std::vector<unsigned char> elf(64, 0);
    elf[0] = 0x7f;
    elf[1] = 'E';
    elf[2] = 'L';
    elf[3] = 'F';
    elf[4] = 2;
    elf[5] = 1;
    elf[16] = 2;
    elf[17] = 0;  // ET_EXEC
    elf[18] = 62;
    elf[19] = 0;  // EM_X86_64
    const auto r = sniff(elf);
    CHECK(r.kind == "elf");
    REQUIRE(r.elf);
    CHECK(r.elf->elf_class == "64");
    CHECK(r.elf->endian == "le");
    CHECK(r.elf->type == "exec");
    CHECK(r.elf->machine == "x64");
}

TEST_CASE("JSON object 与 BOM+空白+array") {
    const auto obj = sniff(from_text("{\"a\":1}"));
    CHECK(obj.kind == "json");
    REQUIRE(obj.json);
    CHECK(obj.json->top_level == "object");

    std::vector<unsigned char> arr = {0xef, 0xbb, 0xbf, '\n', ' ', '['};
    const auto a = sniff(arr);
    CHECK(a.kind == "json");
    REQUIRE(a.json);
    CHECK(a.json->top_level == "array");
}

TEST_CASE("UTF-8 文本") {
    const auto r = sniff(from_text("int main() { return 0; }\n"));
    CHECK(r.kind == "text");
    REQUIRE(r.text);
    CHECK(r.text->encoding == "utf-8");
    CHECK(r.text->preview.find("int main") != std::string::npos);
}

TEST_CASE("含 NUL 的随机二进制 → unknown") {
    const auto r = sniff(bytes({0x00, 0x01, 0x02, 0xff, 0x00, 0x10, 0x20, 0x30}));
    CHECK(r.kind == "unknown");
    CHECK(r.magic == "000102ff00102030");
}

TEST_CASE("JPEG SOF 宽高") {
    std::vector<unsigned char> jpeg = {
        0xff, 0xd8, 0xff, 0xc0, 0x00, 0x0b, 0x08, 0x00, 0x10, 0x00, 0x20, 0x03,
    };
    const auto r = sniff(jpeg);
    CHECK(r.kind == "jpeg");
    REQUIRE(r.jpeg);
    CHECK(r.jpeg->height == 16);
    CHECK(r.jpeg->width == 32);
}

TEST_CASE("GIF89a 逻辑屏") {
    std::vector<unsigned char> gif = {'G', 'I', 'F', '8', '9', 'a', 0x0a, 0x00, 0x14, 0x00};
    const auto r = sniff(gif);
    CHECK(r.kind == "gif");
    REQUIRE(r.gif);
    CHECK(r.gif->version == "89a");
    CHECK(r.gif->width == 10);
    CHECK(r.gif->height == 20);
}

TEST_CASE("ZIP 本地头与空归档") {
    CHECK(sniff(bytes({0x50, 0x4b, 0x03, 0x04, 0x14, 0x00})).kind == "zip");
    CHECK(sniff(bytes({0x50, 0x4b, 0x03, 0x04})).zip->local == true);
    CHECK(sniff(bytes({0x50, 0x4b, 0x05, 0x06, 0x00, 0x00})).zip->local == false);
}

TEST_CASE("PDF 版本") {
    const auto r = sniff(from_text("%PDF-1.7\n"));
    CHECK(r.kind == "pdf");
    REQUIRE(r.pdf);
    CHECK(r.pdf->pdf_version == "1.7");
}
