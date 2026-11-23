#include "core/sniff.hpp"
#include "core/file_input.hpp"
#include <fstream>
#include <iterator>

#include <doctest/doctest.h>

#include <cstdint>
#include <limits>
#include <sstream>
#include <string>
#include <string_view>
#include <vector>

using headx::core::inspect_stream;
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
    REQUIRE(r.size);
    CHECK(*r.size == 0);
}

TEST_CASE("空缓冲且大小未知仍是 empty，size 保持空") {
    const auto unknown = sniff_prefix("-", {}, std::nullopt, std::nullopt);
    CHECK(unknown.kind == "empty");
    CHECK(unknown.magic == "");
    CHECK_FALSE(unknown.size);
    CHECK_FALSE(unknown.modified);
    REQUIRE(unknown.bytes_read);
    CHECK(*unknown.bytes_read == 0);

    const auto known = sniff_prefix("empty.bin", {}, static_cast<std::uint64_t>(0), std::string("2020-01-01T00:00:00Z"));
    CHECK(known.kind == "empty");
    REQUIRE(known.size);
    CHECK(*known.size == 0);
    REQUIRE(known.modified);
    CHECK(*known.modified == "2020-01-01T00:00:00Z");
}

TEST_CASE("inspect_stream 空 stdin 不把未知大小写成 0") {
    headx::core::InspectFlags hex_flags;
    hex_flags.hex_bytes = 4;

    std::istringstream plain_in("", std::ios::binary);
    const auto plain = inspect_stream(plain_in, "-", std::nullopt, std::nullopt, false);
    CHECK(plain.ok);
    CHECK(plain.exit_code == 0);
    CHECK(plain.kind == "empty");
    CHECK_FALSE(plain.size);
    CHECK_FALSE(plain.modified);
    CHECK_FALSE(plain.hex);
    REQUIRE(plain.bytes_read);
    CHECK(*plain.bytes_read == 0);

    std::istringstream hex_in("", std::ios::binary);
    const auto hexed = inspect_stream(hex_in, "-", std::nullopt, std::nullopt, false, hex_flags);
    CHECK(hexed.kind == "empty");
    CHECK_FALSE(hexed.size);
    CHECK_FALSE(hexed.modified);
    REQUIRE(hexed.hex);
    CHECK(hexed.hex->empty());
    REQUIRE(hexed.bytes_read);
    CHECK(*hexed.bytes_read == 0);

    std::istringstream file_in("", std::ios::binary);
    const auto file = inspect_stream(file_in, "empty.bin", static_cast<std::uint64_t>(0),
                                      std::string("2020-01-01T00:00:00Z"), true);
    CHECK(file.kind == "empty");
    REQUIRE(file.size);
    CHECK(*file.size == 0);
    REQUIRE(file.modified);

    std::istringstream text_in("hi\n", std::ios::binary);
    const auto text = inspect_stream(text_in, "-", std::nullopt, std::nullopt, false);
    CHECK(text.kind == "text");
    CHECK_FALSE(text.size);
    CHECK_FALSE(text.modified);
    REQUIRE(text.bytes_read);
    CHECK(*text.bytes_read == 3);

    std::istringstream text_hex_in("hi\n", std::ios::binary);
    const auto text_hex = inspect_stream(text_hex_in, "-", std::nullopt, std::nullopt, false, hex_flags);
    CHECK(text_hex.kind == "text");
    CHECK_FALSE(text_hex.size);
    REQUIRE(text_hex.hex);
    CHECK(*text_hex.hex == "68690a");
    REQUIRE(text_hex.bytes_read);
    CHECK(*text_hex.bytes_read == *text.bytes_read);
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

std::vector<unsigned char> macho_thin(bool little, bool bits64, std::uint32_t cpu, std::uint32_t ft) {
    std::vector<unsigned char> b(16, 0);
    if (little && !bits64) {
        b[0] = 0xce;
        b[1] = 0xfa;
        b[2] = 0xed;
        b[3] = 0xfe;
    } else if (!little && !bits64) {
        b[0] = 0xfe;
        b[1] = 0xed;
        b[2] = 0xfa;
        b[3] = 0xce;
    } else if (little && bits64) {
        b[0] = 0xcf;
        b[1] = 0xfa;
        b[2] = 0xed;
        b[3] = 0xfe;
    } else {
        b[0] = 0xfe;
        b[1] = 0xed;
        b[2] = 0xfa;
        b[3] = 0xcf;
    }
    auto put = [&](std::size_t off, std::uint32_t v) {
        if (little) {
            b[off] = static_cast<unsigned char>(v);
            b[off + 1] = static_cast<unsigned char>(v >> 8);
            b[off + 2] = static_cast<unsigned char>(v >> 16);
            b[off + 3] = static_cast<unsigned char>(v >> 24);
        } else {
            b[off] = static_cast<unsigned char>(v >> 24);
            b[off + 1] = static_cast<unsigned char>(v >> 16);
            b[off + 2] = static_cast<unsigned char>(v >> 8);
            b[off + 3] = static_cast<unsigned char>(v);
        }
    };
    put(4, cpu);
    put(12, ft);
    return b;
}

TEST_CASE("Mach-O thin 32/64 LE/BE") {
    const auto t32le = sniff(macho_thin(true, false, 7, 1));
    CHECK(t32le.kind == "macho");
    REQUIRE(t32le.macho);
    CHECK(t32le.macho->fat == false);
    CHECK(t32le.macho->bits == "32");
    CHECK(t32le.macho->endian == "le");
    CHECK(t32le.macho->cpu == "i386");
    CHECK(t32le.macho->filetype == "object");
    CHECK_FALSE(t32le.macho->nfat_arch);

    const auto t32be = sniff(macho_thin(false, false, 7, 2));
    CHECK(t32be.kind == "macho");
    REQUIRE(t32be.macho);
    CHECK(t32be.macho->bits == "32");
    CHECK(t32be.macho->endian == "be");
    CHECK(t32be.macho->cpu == "i386");
    CHECK(t32be.macho->filetype == "execute");

    const auto t64le = sniff(macho_thin(true, true, 0x0100000c, 2));
    CHECK(t64le.kind == "macho");
    REQUIRE(t64le.macho);
    CHECK(t64le.macho->fat == false);
    CHECK(t64le.macho->bits == "64");
    CHECK(t64le.macho->endian == "le");
    CHECK(t64le.macho->cpu == "arm64");
    CHECK(t64le.macho->filetype == "execute");
    CHECK_FALSE(t64le.macho->nfat_arch);

    const auto t64be = sniff(macho_thin(false, true, 0x01000007, 6));
    CHECK(t64be.kind == "macho");
    REQUIRE(t64be.macho);
    CHECK(t64be.macho->bits == "64");
    CHECK(t64be.macho->endian == "be");
    CHECK(t64be.macho->cpu == "x86_64");
    CHECK(t64be.macho->filetype == "dylib");
}

TEST_CASE("Mach-O fat 32/64 LE/BE 与 nfat_arch 边界") {
    auto fat = [](unsigned char a, unsigned char b, unsigned char c, unsigned char d, bool little,
                  std::uint32_t n) {
        std::vector<unsigned char> buf = {a, b, c, d, 0, 0, 0, 0};
        if (little) {
            buf[4] = static_cast<unsigned char>(n);
            buf[5] = static_cast<unsigned char>(n >> 8);
            buf[6] = static_cast<unsigned char>(n >> 16);
            buf[7] = static_cast<unsigned char>(n >> 24);
        } else {
            buf[4] = static_cast<unsigned char>(n >> 24);
            buf[5] = static_cast<unsigned char>(n >> 16);
            buf[6] = static_cast<unsigned char>(n >> 8);
            buf[7] = static_cast<unsigned char>(n);
        }
        return sniff(buf);
    };

    const auto f32be = fat(0xca, 0xfe, 0xba, 0xbe, false, 2);
    CHECK(f32be.kind == "macho");
    REQUIRE(f32be.macho);
    CHECK(f32be.macho->fat == true);
    CHECK(f32be.macho->bits == "32");
    CHECK(f32be.macho->endian == "be");
    CHECK_FALSE(f32be.macho->cpu);
    CHECK_FALSE(f32be.macho->filetype);
    CHECK(f32be.macho->nfat_arch == 2);

    const auto f32le = fat(0xbe, 0xba, 0xfe, 0xca, true, 1);
    CHECK(f32le.kind == "macho");
    REQUIRE(f32le.macho);
    CHECK(f32le.macho->endian == "le");
    CHECK(f32le.macho->nfat_arch == 1);

    const auto f64be = fat(0xca, 0xfe, 0xba, 0xbf, false, 0);
    CHECK(f64be.kind == "macho");
    REQUIRE(f64be.macho);
    CHECK(f64be.macho->bits == "64");
    CHECK(f64be.macho->nfat_arch == 0);

    const auto f64le = fat(0xbf, 0xba, 0xfe, 0xca, true, 32);
    CHECK(f64le.kind == "macho");
    REQUIRE(f64le.macho);
    CHECK(f64le.macho->endian == "le");
    CHECK(f64le.macho->nfat_arch == 32);

    const auto over = fat(0xca, 0xfe, 0xba, 0xbe, false, 33);
    CHECK(over.kind != "macho");
}

TEST_CASE("Java CAFEBABE major 52 不是 macho") {
    std::vector<unsigned char> java = {0xca, 0xfe, 0xba, 0xbe, 0x00, 0x00, 0x00, 0x34, 0x00, 0x00};
    const auto r = sniff(java);
    CHECK(r.kind != "macho");
}

TEST_CASE("Mach-O thin 仅 4 字节魔数") {
    const auto r = sniff(bytes({0xce, 0xfa, 0xed, 0xfe}));
    CHECK(r.kind == "macho");
    REQUIRE(r.macho);
    CHECK(r.macho->fat == false);
    CHECK(r.macho->bits == "32");
    CHECK(r.macho->endian == "le");
    CHECK_FALSE(r.macho->cpu);
    CHECK_FALSE(r.macho->filetype);
}

TEST_CASE("WASM 8 字节魔数 + little-endian version") {
    const auto v1 = sniff(bytes({0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00, 0x00}));
    CHECK(v1.kind == "wasm");
    REQUIRE(v1.wasm);
    CHECK(v1.wasm->version == 1);
    CHECK_FALSE(v1.macho);

    const auto v0 = sniff(bytes({0x00, 0x61, 0x73, 0x6d, 0x00, 0x00, 0x00, 0x00}));
    CHECK(v0.kind == "wasm");
    REQUIRE(v0.wasm);
    CHECK(v0.wasm->version == 0);

    const auto v2 = sniff(bytes({0x00, 0x61, 0x73, 0x6d, 0x02, 0x00, 0x00, 0x00}));
    CHECK(v2.kind == "wasm");
    REQUIRE(v2.wasm);
    CHECK(v2.wasm->version == 2);
}

TEST_CASE("WASM 不足 8 字节不命中") {
    CHECK(sniff(bytes({0x00, 0x61, 0x73, 0x6d})).kind != "wasm");
    CHECK(sniff(bytes({0x00, 0x61, 0x73, 0x6d, 0x01, 0x00, 0x00})).kind != "wasm");
}

namespace {

void put_le32(std::vector<unsigned char>& b, std::uint32_t v) {
    b.push_back(static_cast<unsigned char>(v));
    b.push_back(static_cast<unsigned char>(v >> 8));
    b.push_back(static_cast<unsigned char>(v >> 16));
    b.push_back(static_cast<unsigned char>(v >> 24));
}

void put_le16(std::vector<unsigned char>& b, std::uint16_t v) {
    b.push_back(static_cast<unsigned char>(v));
    b.push_back(static_cast<unsigned char>(v >> 8));
}

std::vector<unsigned char> bmp_core(std::uint16_t width, std::uint16_t height, std::uint16_t bits_per_pixel) {
    std::vector<unsigned char> b(14, 0);
    b[0] = 'B';
    b[1] = 'M';
    put_le32(b, 12);
    put_le16(b, width);
    put_le16(b, height);
    put_le16(b, 1);
    put_le16(b, bits_per_pixel);
    return b;
}

std::vector<unsigned char> bmp_info(std::int32_t width, std::int32_t height, std::uint16_t bits_per_pixel,
                                    std::uint32_t dib_size = 40) {
    std::vector<unsigned char> b(14, 0);
    b[0] = 'B';
    b[1] = 'M';
    put_le32(b, dib_size);
    put_le32(b, static_cast<std::uint32_t>(width));
    put_le32(b, static_cast<std::uint32_t>(height));
    put_le16(b, 1);
    put_le16(b, bits_per_pixel);
    return b;
}

void put_fourcc(std::vector<unsigned char>& b, std::string_view tag) {
    b.insert(b.end(), tag.begin(), tag.end());
}

std::vector<unsigned char> riff_webp(const std::vector<unsigned char>& chunks) {
    std::vector<unsigned char> out;
    put_fourcc(out, "RIFF");
    put_le32(out, static_cast<std::uint32_t>(4 + chunks.size()));
    put_fourcc(out, "WEBP");
    out.insert(out.end(), chunks.begin(), chunks.end());
    return out;
}

std::vector<unsigned char> webp_chunk(std::string_view fourcc, const std::vector<unsigned char>& payload) {
    std::vector<unsigned char> c;
    put_fourcc(c, fourcc);
    put_le32(c, static_cast<std::uint32_t>(payload.size()));
    c.insert(c.end(), payload.begin(), payload.end());
    if ((payload.size() % 2) != 0) {
        c.push_back(0);
    }
    return c;
}

}  // namespace

TEST_CASE("WebP VP8X canvas 宽高") {
    std::vector<unsigned char> payload(10, 0);
    payload[4] = 9;   // width-1 = 9 → 10
    payload[7] = 19;  // height-1 = 19 → 20
    const auto r = sniff(riff_webp(webp_chunk("VP8X", payload)));
    CHECK(r.kind == "webp");
    REQUIRE(r.webp);
    CHECK(r.webp->width == 10);
    CHECK(r.webp->height == 20);
}

TEST_CASE("WebP VP8 与 VP8L 宽高") {
    std::vector<unsigned char> vp8;
    vp8.insert(vp8.end(), {0x00, 0x00, 0x00, 0x9d, 0x01, 0x2a});
    put_le16(vp8, 10);
    put_le16(vp8, 20);
    const auto lossy = sniff(riff_webp(webp_chunk("VP8 ", vp8)));
    CHECK(lossy.kind == "webp");
    REQUIRE(lossy.webp);
    CHECK(lossy.webp->width == 10);
    CHECK(lossy.webp->height == 20);

    std::vector<unsigned char> vp8l = {0x2f};
    put_le32(vp8l, 9u | (19u << 14));
    const auto lossless = sniff(riff_webp(webp_chunk("VP8L", vp8l)));
    CHECK(lossless.kind == "webp");
    REQUIRE(lossless.webp);
    CHECK(lossless.webp->width == 10);
    CHECK(lossless.webp->height == 20);
}

TEST_CASE("WebP 仅 12 字节魔数宽高为 null") {
    std::vector<unsigned char> header;
    put_fourcc(header, "RIFF");
    put_le32(header, 4);
    put_fourcc(header, "WEBP");
    const auto r = sniff(header);
    CHECK(r.kind == "webp");
    REQUIRE(r.webp);
    CHECK_FALSE(r.webp->width);
    CHECK_FALSE(r.webp->height);
}

TEST_CASE("WebP 不足 12 字节与 WAVE 不命中") {
    CHECK(sniff(from_text("RIFF")).kind != "webp");
    std::vector<unsigned char> short_riff;
    put_fourcc(short_riff, "RIFF");
    put_le32(short_riff, 4);
    put_fourcc(short_riff, "WEB");
    CHECK(sniff(short_riff).kind != "webp");

    std::vector<unsigned char> wave;
    put_fourcc(wave, "RIFF");
    put_le32(wave, 4);
    put_fourcc(wave, "WAVE");
    CHECK(sniff(wave).kind != "webp");
}

TEST_CASE("BMP CORE 与 INFO 头字段") {
    const auto core = sniff(bmp_core(320, 200, 8));
    CHECK(core.kind == "bmp");
    REQUIRE(core.bmp);
    CHECK(core.bmp->width == 320);
    CHECK(core.bmp->height == 200);
    CHECK(core.bmp->bits_per_pixel == 8);

    const auto info = sniff(bmp_info(640, 480, 24));
    CHECK(info.kind == "bmp");
    REQUIRE(info.bmp);
    CHECK(info.bmp->width == 640);
    CHECK(info.bmp->height == 480);
    CHECK(info.bmp->bits_per_pixel == 24);
}

TEST_CASE("BMP 支持的 DIB 长度与负高度") {
    for (const std::uint32_t dib_size : {40u, 52u, 56u, 108u, 124u}) {
        const auto r = sniff(bmp_info(10, -20, 32, dib_size));
        CAPTURE(dib_size);
        CHECK(r.kind == "bmp");
        REQUIRE(r.bmp);
        CHECK(r.bmp->width == 10);
        CHECK(r.bmp->height == 20);
        CHECK(r.bmp->bits_per_pixel == 32);
    }
}

TEST_CASE("BMP INT32_MIN 高度安全取绝对值") {
    const auto r = sniff(bmp_info(1, std::numeric_limits<std::int32_t>::min(), 1));
    CHECK(r.kind == "bmp");
    REQUIRE(r.bmp);
    CHECK(r.bmp->height == 2147483648ull);
}

TEST_CASE("BMP 非法 DIB 长度与字段截断") {
    CHECK(sniff(bmp_info(1, 1, 24, 16)).kind != "bmp");

    auto truncated = bmp_info(1, 1, 24);
    truncated.resize(25);
    CHECK(sniff(truncated).kind != "bmp");
    CHECK(sniff(bytes({'B', 'M'})).kind != "bmp");

    auto without_bpp = bmp_info(7, 9, 24);
    without_bpp.resize(26);
    const auto r = sniff(without_bpp);
    CHECK(r.kind == "bmp");
    REQUIRE(r.bmp);
    CHECK(r.bmp->width == 7);
    CHECK(r.bmp->height == 9);
    CHECK_FALSE(r.bmp->bits_per_pixel.has_value());
}

TEST_CASE("TIFF classic 与 BigTIFF 大小端") {
    const auto classic_le = sniff(bytes({0x49, 0x49, 0x2a, 0x00}));
    CHECK(classic_le.kind == "tiff");
    REQUIRE(classic_le.tiff);
    CHECK(classic_le.tiff->byte_order == "little");
    CHECK(classic_le.tiff->bigtiff == false);

    const auto classic_be = sniff(bytes({0x4d, 0x4d, 0x00, 0x2a}));
    CHECK(classic_be.kind == "tiff");
    REQUIRE(classic_be.tiff);
    CHECK(classic_be.tiff->byte_order == "big");
    CHECK(classic_be.tiff->bigtiff == false);

    const auto big_le = sniff(bytes({0x49, 0x49, 0x2b, 0x00}));
    CHECK(big_le.kind == "tiff");
    REQUIRE(big_le.tiff);
    CHECK(big_le.tiff->byte_order == "little");
    CHECK(big_le.tiff->bigtiff == true);

    const auto big_be = sniff(bytes({0x4d, 0x4d, 0x00, 0x2b}));
    CHECK(big_be.kind == "tiff");
    REQUIRE(big_be.tiff);
    CHECK(big_be.tiff->byte_order == "big");
    CHECK(big_be.tiff->bigtiff == true);
}

TEST_CASE("TIFF 截断与版本不匹配不命中") {
    CHECK(sniff(bytes({0x49, 0x49, 0x2a})).kind != "tiff");
    CHECK(sniff(bytes({0x49, 0x49, 0x2c, 0x00})).kind != "tiff");
    CHECK(sniff(bytes({0x4d, 0x4d, 0x2a, 0x00})).kind != "tiff");
}

TEST_CASE("文件句柄缓冲跨边界读取与随机定位保持一致") {
    const auto path = std::filesystem::path(HEADX_REPO_ROOT) / "xutils-cpp/tests/headx/test_cli.cpp";
    std::ifstream reference(path, std::ios::binary);
    REQUIRE(reference.good());
    const std::string expected{std::istreambuf_iterator<char>(reference), std::istreambuf_iterator<char>()};
    REQUIRE(expected.size() > 65536);
    headx::core::FileInput file(path);
    REQUIRE(file.exit_code == 0);
    REQUIRE(file.size);
    CHECK(*file.size == expected.size());
    REQUIRE(file.modified);
    auto& input = file.stream();
    CHECK(input.get() == static_cast<unsigned char>(expected[0]));
    CHECK(input.tellg() == std::streampos(1));
    input.seekg(65534, std::ios::beg);
    char boundary[5]{};
    input.read(boundary, 5);
    REQUIRE(input.gcount() == 5);
    CHECK(std::string(boundary, 5) == expected.substr(65534, 5));
    input.seekg(-3, std::ios::cur);
    CHECK(input.tellg() == std::streampos(65536));
    CHECK(input.get() == static_cast<unsigned char>(expected[65536]));
    input.seekg(-1, std::ios::end);
    CHECK(input.get() == static_cast<unsigned char>(expected.back()));
    CHECK(input.get() == std::char_traits<char>::eof());
    input.clear();
    input.seekg(0);
    const std::string actual{std::istreambuf_iterator<char>(input), std::istreambuf_iterator<char>()};
    CHECK(actual == expected);
}

TEST_CASE("文件句柄拒绝目录并明确报告不存在的路径") {
    const auto root = std::filesystem::path(HEADX_REPO_ROOT);
    headx::core::FileInput directory(root);
    CHECK(directory.exit_code == 3);
    CHECK(directory.error_code == "is_directory");
    const auto path = root / "xutils-cpp/tests/headx/test_cli.cpp" / "missing-child";
    headx::core::FileInput missing(path);
    CHECK(missing.exit_code == 4);
    CHECK(missing.error_code == "not_found");
}
