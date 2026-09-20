#include "core/encoding.hpp"

#include <doctest/doctest.h>

#include <string>
#include <vector>

using encx::core::detect;
using encx::core::encode_from_utf8;
using encx::core::decode_to_utf8;
using encx::core::Encoding;
using encx::core::Newline;
using encx::core::parse_encoding;
using encx::core::rewrite_newlines;

namespace {

std::vector<std::byte> bytes_of(std::string_view s) {
    std::vector<std::byte> b(s.size());
    for (std::size_t i = 0; i < s.size(); ++i) {
        b[i] = static_cast<std::byte>(static_cast<unsigned char>(s[i]));
    }
    return b;
}

}  // namespace

TEST_CASE("空缓冲为 utf-8 / none / valid_utf8") {
    const auto d = detect({});
    CHECK(d.encoding == Encoding::Utf8);
    CHECK(d.newline == Newline::None);
    CHECK(d.valid_utf8);
    CHECK_FALSE(d.binary);
}

TEST_CASE("UTF-8 BOM") {
    const unsigned char raw[] = {0xef, 0xbb, 0xbf, 'a', '\n'};
    std::vector<std::byte> b;
    for (unsigned char c : raw) {
        b.push_back(static_cast<std::byte>(c));
    }
    const auto d = detect(b);
    CHECK(d.encoding == Encoding::Utf8Bom);
    CHECK(d.bom_hex == "efbbbf");
    CHECK(d.valid_utf8);
    CHECK(d.newline == Newline::Lf);
}

TEST_CASE("utf-16le/be encode 不以 BOM 开头且可 detect 往返") {
    const auto le = encode_from_utf8("hi\n", Encoding::Utf16Le);
    REQUIRE(le);
    REQUIRE(le->size() >= 2);
    const bool le_bom = (*le)[0] == std::byte{0xff} && (*le)[1] == std::byte{0xfe};
    CHECK_FALSE(le_bom);
    const auto dle = detect(*le);
    CHECK(dle.encoding == Encoding::Utf16Le);
    CHECK(dle.bom_hex.empty());
    CHECK(dle.newline == Newline::Lf);
    const auto back_le = decode_to_utf8(*le, Encoding::Utf16Le);
    REQUIRE(back_le.ok);
    CHECK(back_le.utf8 == "hi\n");

    const auto be = encode_from_utf8("hi\n", Encoding::Utf16Be);
    REQUIRE(be);
    REQUIRE(be->size() >= 2);
    const bool be_bom = (*be)[0] == std::byte{0xfe} && (*be)[1] == std::byte{0xff};
    CHECK_FALSE(be_bom);
    const auto dbe = detect(*be);
    CHECK(dbe.encoding == Encoding::Utf16Be);
    CHECK(dbe.bom_hex.empty());
    const auto back_be = decode_to_utf8(*be, Encoding::Utf16Be);
    REQUIRE(back_be.ok);
    CHECK(back_be.utf8 == "hi\n");
}

TEST_CASE("严格 UTF-8 拒绝过长编码") {
    std::vector<std::byte> b{std::byte{0xc0}, std::byte{0x80}};
    CHECK_FALSE(encx::core::is_valid_utf8(b));
    const auto d = detect(b);
    CHECK(d.encoding != Encoding::Utf8);
}

TEST_CASE("LF / CRLF / mixed 与 rewrite 不在末尾添换行") {
    CHECK(encx::core::detect_newline("a\nb") == Newline::Lf);
    CHECK(encx::core::detect_newline("a\r\nb") == Newline::Crlf);
    CHECK(encx::core::detect_newline("a\nb\r\nc") == Newline::Mixed);
    CHECK(encx::core::detect_newline("abc") == Newline::None);
    CHECK(rewrite_newlines("a\nb", Newline::Crlf) == "a\r\nb");
    CHECK(rewrite_newlines("no-nl", Newline::Crlf) == "no-nl");
}

TEST_CASE("含 NUL → binary") {
    std::vector<std::byte> b{std::byte{'a'}, std::byte{0}, std::byte{'b'}};
    const auto d = detect(b);
    CHECK(d.encoding == Encoding::Binary);
    CHECK(d.binary);
}

TEST_CASE("parse_encoding 别名") {
    CHECK(parse_encoding("UTF8") == Encoding::Utf8);
    CHECK(parse_encoding("utf8-bom") == Encoding::Utf8Bom);
    CHECK(parse_encoding("utf-16-le") == Encoding::Utf16Le);
    CHECK(parse_encoding("gb18030") == Encoding::Gb18030);
    CHECK(parse_encoding("GB-18030") == Encoding::Gb18030);
    CHECK_FALSE(parse_encoding("latin-1").has_value());
    CHECK_FALSE(parse_encoding("auto").has_value());
}

TEST_CASE("GBK 中文往返") {
    const auto utf8 = std::string("中");
    const auto gbk = encode_from_utf8(utf8, Encoding::Gbk);
    REQUIRE(gbk);
    REQUIRE(gbk->size() == 2);
    CHECK(static_cast<unsigned char>((*gbk)[0]) == 0xd6);
    CHECK(static_cast<unsigned char>((*gbk)[1]) == 0xd0);
    const auto d = detect(*gbk);
    CHECK(d.encoding == Encoding::Gbk);
    const auto back = decode_to_utf8(*gbk, Encoding::Gbk);
    REQUIRE(back.ok);
    CHECK(back.utf8 == utf8);
}

TEST_CASE("四字节 GB18030 detect 为 gb18030") {
    std::vector<std::byte> four{std::byte{0x81}, std::byte{0x30}, std::byte{0x81}, std::byte{0x30}};
    CHECK(encx::core::is_valid_gb18030_bytes(four));
    CHECK_FALSE(encx::core::is_valid_gbk_bytes(four));
    const auto d = detect(four);
    CHECK(d.encoding == Encoding::Gb18030);
    CHECK_FALSE(d.binary);
    const auto back = decode_to_utf8(four, Encoding::Gb18030);
    CHECK(back.ok);
}

TEST_CASE("双字节 + 四字节混合仍为 gb18030") {
    std::vector<std::byte> mixed{
        std::byte{0xd6}, std::byte{0xd0}, std::byte{0x81}, std::byte{0x30}, std::byte{0x81}, std::byte{0x30}};
    CHECK_FALSE(encx::core::is_valid_gbk_bytes(mixed));
    CHECK(encx::core::is_valid_gb18030_bytes(mixed));
    const auto d = detect(mixed);
    CHECK(d.encoding == Encoding::Gb18030);
}

TEST_CASE("需四字节的 Unicode 经 GB18030 往返") {
    const auto utf8 = std::string("😀");
    const auto gb = encode_from_utf8(utf8, Encoding::Gb18030);
    REQUIRE(gb);
    REQUIRE(gb->size() == 4);
    CHECK_FALSE(encx::core::is_valid_gbk_bytes(*gb));
    const auto d = detect(*gb);
    CHECK(d.encoding == Encoding::Gb18030);
    const auto back = decode_to_utf8(*gb, Encoding::Gb18030);
    REQUIRE(back.ok);
    CHECK(back.utf8 == utf8);
}

TEST_CASE("utf-8 与 utf-8-bom 编码字节不同") {
    const auto a = encode_from_utf8("x", Encoding::Utf8);
    const auto b = encode_from_utf8("x", Encoding::Utf8Bom);
    REQUIRE(a);
    REQUIRE(b);
    CHECK(*a != *b);
    CHECK(b->size() == a->size() + 3);
}

TEST_CASE("TAB/LF/CR 不是 reportable control") {
    CHECK_FALSE(encx::core::is_reportable_control(U'\t'));
    CHECK_FALSE(encx::core::is_reportable_control(U'\n'));
    CHECK_FALSE(encx::core::is_reportable_control(U'\r'));
    CHECK(encx::core::is_reportable_control(U'\0'));
    CHECK(encx::core::is_reportable_control(U'\x1b'));
    CHECK(encx::core::is_reportable_control(U'\x7f'));
    CHECK(encx::core::is_reportable_control(0x80));
    CHECK_FALSE(encx::core::is_reportable_control(U'A'));
}

TEST_CASE("count_control_characters UTF-8 续字节不当 C1") {
    // "中" UTF-8 E4 B8 AD — 续字节 0xB8/0xAD 若按原始字节会误计
    const auto utf8 = bytes_of("中\n");
    CHECK(encx::core::count_control_characters(utf8, Encoding::Utf8) == 0);
    std::vector<std::byte> esc{std::byte{'a'}, std::byte{0x1b}, std::byte{'\n'}};
    CHECK(encx::core::count_control_characters(esc, Encoding::Utf8) == 1);
    std::vector<std::byte> c1{std::byte{0xc2}, std::byte{0x80}};
    CHECK(encx::core::count_control_characters(c1, Encoding::Utf8) == 1);
    std::vector<std::byte> nul{std::byte{'h'}, std::byte{'i'}, std::byte{0}, std::byte{0x1b}, std::byte{'z'}};
    CHECK(encx::core::count_control_characters(nul, Encoding::Binary) >= 2);
}
