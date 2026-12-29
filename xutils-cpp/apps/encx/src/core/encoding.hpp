#pragma once

#include <cstddef>
#include <cstdint>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace encx::core {

enum class Encoding {
    Utf8,
    Utf8Bom,
    Utf16Le,
    Utf16Be,
    Gbk,
    Gb18030,
    // 显式转换编码不会由 detect / auto 产出。
    Iso88591,
    ShiftJis,
    Cp932,
    Windows1252,
    Binary,
    Unknown,
};

enum class Newline {
    Lf,
    Crlf,
    Cr,
    Mixed,
    None,
};

std::string encoding_name(Encoding enc);
std::string encoding_human(Encoding enc);
std::string newline_name(Newline nl);
std::string newline_human(Newline nl);

// 检测白名单不含显式转换编码与 auto。
std::optional<Encoding> parse_encoding(std::string_view name);
// 仅 convert 接受显式遗留编码及其固定别名。
std::optional<Encoding> parse_convert_encoding(std::string_view name);
std::optional<Newline> parse_newline(std::string_view name);

// 链接到的 iconv 实现标识。映射边界以该后端实测为准。
const char* linked_iconv_backend();

bool is_text_encoding(Encoding enc);

// 判定依据仅描述实际观察，不承诺能唯一还原创建文件时使用的编码。
enum class EncodingBasis { Empty, Bom, Ascii, Utf8, Heuristic, Binary, Unknown };

struct DetectResult {
    Encoding encoding = Encoding::Unknown;
    EncodingBasis basis = EncodingBasis::Unknown;
    Newline newline = Newline::None;
    std::string bom_hex;  // 小写无空格；空表示无 BOM
    bool valid_utf8 = false;
    bool binary = false;
};

DetectResult detect(std::span<const std::byte> bytes);

struct CodecResult {
    bool ok = false;
    std::string utf8;
    std::string error;
};

// 解码为无 BOM 的 UTF-8 文本。binary/unknown 失败。
CodecResult decode_to_utf8(std::span<const std::byte> bytes, Encoding enc);
std::optional<std::vector<std::byte>> encode_from_utf8(std::string_view utf8, Encoding enc);

Newline detect_newline(std::string_view utf8);
std::string rewrite_newlines(std::string_view utf8, Newline target);

bool is_valid_utf8(std::span<const std::byte> bytes);
bool is_valid_gbk_bytes(std::span<const std::byte> bytes);
// 整段可解析，且至少含一段 GBK 不能表示的四字节（81–FE 30–39 81–FE 30–39）。
bool is_valid_gb18030_bytes(std::span<const std::byte> bytes);

// C0（不含 TAB/LF/CR）、DEL、C1。文本编码按 Unicode 码位计；否则按原始字节。
bool is_reportable_control(char32_t cp);
std::uint64_t count_control_characters(std::span<const std::byte> bytes, Encoding enc);

}  // namespace encx::core
