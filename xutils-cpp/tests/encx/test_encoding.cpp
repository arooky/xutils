#include "core/encoding.hpp"

#include <doctest/doctest.h>

#include <ostream>
#include <string>
#include <vector>

using encx::core::detect;
using encx::core::encode_from_utf8;
using encx::core::decode_to_utf8;
using encx::core::Encoding;
using encx::core::EncodingBasis;
using encx::core::Newline;
using encx::core::parse_convert_encoding;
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
    CHECK(d.basis == EncodingBasis::Empty);
    CHECK(d.encoding == Encoding::Utf8);
    CHECK(d.newline == Newline::None);
    CHECK(d.valid_utf8);
    CHECK_FALSE(d.binary);
}

TEST_CASE("判定依据区分只含 ASCII、多字节 UTF-8、文件头标记与编码推断") {
    CHECK(detect(bytes_of("id,name\n1,Alice\n")).basis == EncodingBasis::Ascii);
    CHECK(detect(bytes_of("id,姓名\n")).basis == EncodingBasis::Utf8);
    const auto invalid = detect(bytes_of("\xef\xbb\xbf\xff"));
    CHECK(invalid.basis == EncodingBasis::Bom);
    CHECK_FALSE(invalid.valid_utf8);
    CHECK(detect(bytes_of("\xc4\xe3\xba\xc3")).basis == EncodingBasis::Heuristic);
    CHECK(detect(bytes_of(std::string_view("A\0B", 3))).basis == EncodingBasis::Binary);
    CHECK(detect(bytes_of("\xff")).basis == EncodingBasis::Unknown);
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

std::vector<std::byte> raw_bytes(std::initializer_list<unsigned char> bytes) {
    std::vector<std::byte> out;
    out.reserve(bytes.size());
    for (unsigned char c : bytes) {
        out.push_back(std::byte{c});
    }
    return out;
}

bool same_bytes(const std::vector<std::byte>& got, std::initializer_list<unsigned char> expect) {
    return got == raw_bytes(expect);
}

TEST_CASE("parse_convert_encoding 只在转换入口接受新名称") {
    CHECK(parse_convert_encoding("ISO-8859-1") == Encoding::Iso88591);
    CHECK(parse_convert_encoding("Latin-1") == Encoding::Iso88591);
    CHECK(parse_convert_encoding("LATIN1") == Encoding::Iso88591);
    CHECK(parse_convert_encoding("shift-jis") == Encoding::ShiftJis);
    CHECK(parse_convert_encoding("SHIFT_JIS") == Encoding::ShiftJis);
    CHECK(parse_convert_encoding("SJIS") == Encoding::ShiftJis);
    CHECK(parse_convert_encoding("utf-8") == Encoding::Utf8);
    CHECK_FALSE(parse_encoding("iso-8859-1").has_value());
    CHECK_FALSE(parse_encoding("shift_jis").has_value());
    CHECK_FALSE(parse_encoding("sjis").has_value());
    CHECK(parse_convert_encoding("CP932") == Encoding::Cp932);
    CHECK(parse_convert_encoding("mS932") == Encoding::Cp932);
    CHECK(parse_convert_encoding("WINDOWS-1252") == Encoding::Windows1252);
    CHECK(parse_convert_encoding("Cp1252") == Encoding::Windows1252);
    for (const auto name : {"cp932", "ms932", "windows-1252", "cp1252"}) {
        CHECK_FALSE(parse_encoding(name));
    }
    for (const auto name : {"cp-932", "windows1252", "windows-31j", "MS_Kanji", "CP932//IGNORE",
                            "WINDOWS-1252//TRANSLIT", "сp932"}) {
        CHECK_FALSE(parse_convert_encoding(name));
    }
    CHECK(encx::core::encoding_name(Encoding::Cp932) == "cp932");
    CHECK(encx::core::encoding_name(Encoding::Windows1252) == "windows-1252");
    CHECK(encx::core::encoding_human(Encoding::Cp932) == "CP932");
    CHECK(encx::core::encoding_human(Encoding::Windows1252) == "Windows-1252");
    CHECK_FALSE(encx::core::is_text_encoding(Encoding::Cp932));
    CHECK_FALSE(encx::core::is_text_encoding(Encoding::Windows1252));
    CHECK_FALSE(parse_convert_encoding("shiftjis").has_value());
    CHECK_FALSE(parse_convert_encoding("iso8859-1").has_value());
    CHECK(encx::core::encoding_name(Encoding::Iso88591) == "iso-8859-1");
    CHECK(encx::core::encoding_name(Encoding::ShiftJis) == "shift-jis");
    const std::string backend = encx::core::linked_iconv_backend();
    CHECK((backend == "gnu-libiconv-1.18" || backend == "glibc"));
}

TEST_CASE("ISO-8859-1 全部 256 字节往返，C1 不是 Windows-1252") {
    std::vector<std::byte> all(256);
    for (int i = 0; i < 256; ++i) {
        all[static_cast<std::size_t>(i)] = std::byte{static_cast<unsigned char>(i)};
    }
    const auto decoded = decode_to_utf8(all, Encoding::Iso88591);
    REQUIRE(decoded.ok);
    CHECK(static_cast<unsigned char>(decoded.utf8[0]) == 0x00);
    CHECK(static_cast<unsigned char>(decoded.utf8[0x80]) == 0xc2);
    CHECK(static_cast<unsigned char>(decoded.utf8[0x81]) == 0x80);
    CHECK(decoded.utf8.find("\u20AC") == std::string::npos);
    const auto back = encode_from_utf8(decoded.utf8, Encoding::Iso88591);
    REQUIRE(back);
    CHECK(*back == all);
    CHECK_FALSE(encode_from_utf8("\u20AC", Encoding::Iso88591));
    CHECK_FALSE(encode_from_utf8("\U0001F600", Encoding::Iso88591));
    CHECK_FALSE(encode_from_utf8("\U000E0001", Encoding::Iso88591));
    const auto y = encode_from_utf8("\u00FF", Encoding::Iso88591);
    REQUIRE(y);
    CHECK(y->size() == 1);
    CHECK((*y)[0] == std::byte{0xff});
}

TEST_CASE("ISO-8859-1 把 NUL 与形似 BOM 的字节当内容") {
    const auto nul = raw_bytes({0x00, 0x41});
    CHECK(detect(nul).encoding == Encoding::Binary);
    const auto decoded_nul = decode_to_utf8(nul, Encoding::Iso88591);
    REQUIRE(decoded_nul.ok);
    CHECK(decoded_nul.utf8.size() == 2);
    CHECK(decoded_nul.utf8[0] == '\0');
    CHECK(decoded_nul.utf8[1] == 'A');
    const auto bom = raw_bytes({0xef, 0xbb, 0xbf});
    CHECK(detect(bom).encoding == Encoding::Utf8Bom);
    const auto decoded_bom = decode_to_utf8(bom, Encoding::Iso88591);
    REQUIRE(decoded_bom.ok);
    CHECK(decoded_bom.utf8 == "\u00EF\u00BB\u00BF");
    const auto back = encode_from_utf8(decoded_bom.utf8, Encoding::Iso88591);
    REQUIRE(back);
    CHECK(*back == bom);
    const auto as_utf8 = encode_from_utf8(decoded_bom.utf8, Encoding::Utf8);
    REQUIRE(as_utf8);
    CHECK(same_bytes(*as_utf8, {0xc3, 0xaf, 0xc2, 0xbb, 0xc2, 0xbf}));
}

TEST_CASE("显式 Shift_JIS 不改变自动检测") {
    const auto kana = raw_bytes({0x82, 0xa0});
    CHECK(detect(kana).encoding == Encoding::Gbk);
    CHECK(detect(raw_bytes({0x80})).encoding == Encoding::Unknown);
    CHECK(detect(raw_bytes({0xff})).encoding == Encoding::Unknown);
    CHECK_FALSE(encx::core::is_text_encoding(Encoding::Iso88591));
    CHECK_FALSE(encx::core::is_text_encoding(Encoding::ShiftJis));
}

TEST_CASE("Shift_JIS 日文、半角假名与非法序列") {
    const auto a = encode_from_utf8("\u3042", Encoding::ShiftJis);
    REQUIRE(a);
    CHECK(same_bytes(*a, {0x82, 0xa0}));
    const auto kata = encode_from_utf8("\u30A2", Encoding::ShiftJis);
    REQUIRE(kata);
    CHECK(same_bytes(*kata, {0x83, 0x41}));
    const auto kanji = encode_from_utf8("\u4E9C", Encoding::ShiftJis);
    REQUIRE(kanji);
    CHECK(same_bytes(*kanji, {0x88, 0x9f}));
    const auto hi = encode_from_utf8("\u65E5", Encoding::ShiftJis);
    REQUIRE(hi);
    CHECK(same_bytes(*hi, {0x93, 0xfa}));
    const auto half = encode_from_utf8("\uFF71", Encoding::ShiftJis);
    REQUIRE(half);
    CHECK(same_bytes(*half, {0xb1}));
    CHECK(half->size() == 1);
    CHECK_FALSE(decode_to_utf8(raw_bytes({0x82}), Encoding::ShiftJis).ok);
    CHECK_FALSE(decode_to_utf8(raw_bytes({0x82, 0x00}), Encoding::ShiftJis).ok);
    CHECK_FALSE(decode_to_utf8(raw_bytes({0x82, 0x7f}), Encoding::ShiftJis).ok);
    CHECK_FALSE(decode_to_utf8(raw_bytes({0x87, 0x40}), Encoding::ShiftJis).ok);
    CHECK_FALSE(decode_to_utf8(raw_bytes({0xed, 0x40}), Encoding::ShiftJis).ok);
    CHECK_FALSE(decode_to_utf8(raw_bytes({0xfa, 0x40}), Encoding::ShiftJis).ok);
    CHECK_FALSE(encode_from_utf8("\U0001F600", Encoding::ShiftJis));
    CHECK_FALSE(encode_from_utf8("\u20AC", Encoding::ShiftJis));
    CHECK_FALSE(encode_from_utf8("\U000E0001", Encoding::ShiftJis));
    CHECK_FALSE(encode_from_utf8("\uFFFD", Encoding::ShiftJis));
}

TEST_CASE("Shift_JIS 反斜杠日元、上划线与波浪号按链接后端可逆") {
    const auto yen = encode_from_utf8("\u00A5", Encoding::ShiftJis);
    REQUIRE(yen);
    CHECK(same_bytes(*yen, {0x5c}));
    const auto yen_back = decode_to_utf8(*yen, Encoding::ShiftJis);
    REQUIRE(yen_back.ok);
    CHECK(yen_back.utf8 == "\u00A5");
    const auto over = encode_from_utf8("\u203E", Encoding::ShiftJis);
    REQUIRE(over);
    CHECK(same_bytes(*over, {0x7e}));
    CHECK(decode_to_utf8(raw_bytes({0x5c}), Encoding::ShiftJis).utf8 == "\u00A5");
    CHECK(decode_to_utf8(raw_bytes({0x7e}), Encoding::ShiftJis).utf8 == "\u203E");
    CHECK_FALSE(encode_from_utf8("\\", Encoding::ShiftJis));
    CHECK_FALSE(encode_from_utf8("~", Encoding::ShiftJis));
    const auto wave = encode_from_utf8("\u301C", Encoding::ShiftJis);
    REQUIRE(wave);
    CHECK(same_bytes(*wave, {0x81, 0x60}));
    const auto bar = encode_from_utf8("\u2015", Encoding::ShiftJis);
    REQUIRE(bar);
    CHECK(same_bytes(*bar, {0x81, 0x5c}));
    CHECK_FALSE(encode_from_utf8("\uFF5E", Encoding::ShiftJis));
    CHECK_FALSE(encode_from_utf8("\u2014", Encoding::ShiftJis));
    const std::string backend = encx::core::linked_iconv_backend();
    const auto ud = raw_bytes({0xf0, 0x40});
    const auto ud_dec = decode_to_utf8(ud, Encoding::ShiftJis);
    if (backend == "gnu-libiconv-1.18") {
        REQUIRE(ud_dec.ok);
        CHECK(ud_dec.utf8 == "\uE000");
        const auto ud_enc = encode_from_utf8(ud_dec.utf8, Encoding::ShiftJis);
        REQUIRE(ud_enc);
        CHECK(*ud_enc == ud);
    } else {
        CHECK(backend == "glibc");
        CHECK_FALSE(ud_dec.ok);
    }
}

TEST_CASE("CP932 后端映射、扩展与精确往返拒绝") {
    const bool gnu = std::string(encx::core::linked_iconv_backend()) == "gnu-libiconv-1.18";
    INFO(encx::core::linked_iconv_backend());
    const auto check_roundtrip = [](std::initializer_list<unsigned char> raw, std::string_view utf8) {
        const auto bytes = raw_bytes(raw);
        const auto decoded = decode_to_utf8(bytes, Encoding::Cp932);
        REQUIRE(decoded.ok);
        CHECK(decoded.utf8 == utf8);
        const auto encoded = encode_from_utf8(utf8, Encoding::Cp932);
        REQUIRE(encoded);
        CHECK(*encoded == bytes);
    };
    check_roundtrip({0x5c}, "\\");
    check_roundtrip({0x7e}, "~");
    check_roundtrip({0x81, 0x60}, gnu ? "\u301C" : "\uFF5E");
    check_roundtrip({0x87, 0x40}, "\u2460");
    check_roundtrip({0xfa, 0x40}, "\u2170");
    check_roundtrip({0xfa, 0x5c}, "\u7E8A");
    check_roundtrip({0x81, 0xe0}, "\u2252");
    check_roundtrip({0xf0, 0x40}, "\uE000");
    if (gnu) {
        check_roundtrip({0xfa, 0x4a}, "\u2160");
        check_roundtrip({0xfa, 0x54}, "\uFFE2");
        CHECK_FALSE(decode_to_utf8(raw_bytes({0x87, 0x54}), Encoding::Cp932).ok);
    } else {
        check_roundtrip({0x87, 0x54}, "\u2160");
        check_roundtrip({0x81, 0xca}, "\uFFE2");
        CHECK_FALSE(decode_to_utf8(raw_bytes({0xfa, 0x4a}), Encoding::Cp932).ok);
        CHECK_FALSE(decode_to_utf8(raw_bytes({0xfa, 0x54}), Encoding::Cp932).ok);
    }
    for (const auto raw : {raw_bytes({0xed, 0x40}), raw_bytes({0xee, 0xf9}), raw_bytes({0x87, 0x90}),
                           raw_bytes({0x82}), raw_bytes({0x82, 0x7f}), raw_bytes({0x82, 0x00})}) {
        const auto decoded = decode_to_utf8(raw, Encoding::Cp932);
        CHECK_FALSE(decoded.ok);
        CHECK(decoded.utf8.empty());
    }
    CHECK_FALSE(encode_from_utf8(gnu ? "\uFF5E" : "\u301C", Encoding::Cp932));
    for (const auto utf8 : {"\u00A5", "\u203E", "\U0001F600", "\u20AC", "\U000E0001"}) {
        CHECK_FALSE(encode_from_utf8(utf8, Encoding::Cp932));
    }
    CHECK_FALSE(encode_from_utf8("\xc0\x80", Encoding::Cp932));
    CHECK(detect(raw_bytes({0x87, 0x40})).encoding == Encoding::Gbk);
    CHECK(detect(raw_bytes({0x5c, 0x7e})).encoding == Encoding::Utf8);
}

TEST_CASE("Windows-1252 所有已分配字节往返并拒绝五个未分配字节") {
    INFO(encx::core::linked_iconv_backend());
    for (unsigned int i = 0; i < 256; ++i) {
        const auto bytes = raw_bytes({static_cast<unsigned char>(i)});
        const auto decoded = decode_to_utf8(bytes, Encoding::Windows1252);
        if (i == 0x81 || i == 0x8d || i == 0x8f || i == 0x90 || i == 0x9d) {
            CHECK_FALSE(decoded.ok);
            CHECK(decoded.utf8.empty());
        } else {
            REQUIRE(decoded.ok);
            const auto encoded = encode_from_utf8(decoded.utf8, Encoding::Windows1252);
            REQUIRE(encoded);
            CHECK(*encoded == bytes);
        }
    }
    const auto punctuation = raw_bytes({0x80, 0x91, 0x92, 0x93, 0x94});
    const auto decoded = decode_to_utf8(punctuation, Encoding::Windows1252);
    REQUIRE(decoded.ok);
    CHECK(decoded.utf8 == "\u20AC\u2018\u2019\u201C\u201D");
    CHECK(decode_to_utf8(raw_bytes({0x80}), Encoding::Iso88591).utf8 == "\u0080");
    for (const auto utf8 : {"\u0081", "\u008D", "\u008F", "\u0090", "\u009D", "\u0080", "\u4E2D",
                            "\U0001F600", "\U000E0001"}) {
        CHECK_FALSE(encode_from_utf8(utf8, Encoding::Windows1252));
    }
    CHECK_FALSE(encode_from_utf8("\xc0\x80", Encoding::Windows1252));
    CHECK(detect(raw_bytes({0x80})).encoding == Encoding::Unknown);
    const auto bom = raw_bytes({0xef, 0xbb, 0xbf});
    CHECK(detect(bom).encoding == Encoding::Utf8Bom);
    CHECK(decode_to_utf8(bom, Encoding::Windows1252).utf8 == "\u00EF\u00BB\u00BF");
    for (const auto enc : {Encoding::Cp932, Encoding::Windows1252}) {
        const auto empty = encode_from_utf8({}, enc);
        REQUIRE(empty);
        CHECK(empty->empty());
    }
}
