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

TEST_CASE("UTF-16LE BOM 往返") {
    const auto encoded = encode_from_utf8("hi\n", Encoding::Utf16Le);
    REQUIRE(encoded);
    const auto d = detect(*encoded);
    CHECK(d.encoding == Encoding::Utf16Le);
    CHECK(d.newline == Newline::Lf);
    const auto back = decode_to_utf8(*encoded, Encoding::Utf16Le);
    REQUIRE(back.ok);
    CHECK(back.utf8 == "hi\n");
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

TEST_CASE("utf-8 与 utf-8-bom 编码字节不同") {
    const auto a = encode_from_utf8("x", Encoding::Utf8);
    const auto b = encode_from_utf8("x", Encoding::Utf8Bom);
    REQUIRE(a);
    REQUIRE(b);
    CHECK(*a != *b);
    CHECK(b->size() == a->size() + 3);
}
