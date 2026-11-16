#pragma once

#include <string_view>

namespace encx::cli {

inline constexpr std::string_view kHelpDescription =
    "encx — 文本编码与换行检查/转换。inspect / find 只读；convert / newline 对文件就地改写，单独 - 把结果写到 stdout；completion / man 只输出静态脚本或 roff。";

inline constexpr std::string_view kExampleInspect = "encx inspect samples/fixtures/tree/src/main.cpp";

inline constexpr std::string_view kExampleNewline =
    "encx newline samples/fixtures/tree/src/main.cpp --to crlf --dry-run";

inline constexpr std::string_view kExampleConvert =
    "encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to utf-8-bom --dry-run --json";

inline constexpr std::string_view kExampleFind = "encx find samples/fixtures/tree";

inline constexpr std::string_view kExampleFindJson =
    "encx find --json --not utf-8 samples/fixtures/tree/src/main.cpp";

inline constexpr std::string_view kExampleFindNotGbk =
    "encx find --not gbk samples/fixtures/tree/src/main.cpp";

inline constexpr std::string_view kExampleInspectControls =
    "encx inspect --control-characters samples/fixtures/tree/src/main.cpp";

inline constexpr std::string_view kExampleFindExclude =
    "encx find --exclude \"*.bin\" samples/fixtures/tree";

inline constexpr std::string_view kExampleInspectStdin = "encx inspect -";

inline constexpr std::string_view kExampleConvertStdinDry =
    "encx convert - --to utf-8-bom --dry-run";

inline constexpr std::string_view kExampleConvertGb18030 =
    "encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to gb18030 --dry-run";

inline constexpr std::string_view kExampleConvertBackupDry =
    "encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to utf-8-bom --backup --dry-run";

inline constexpr std::string_view kExampleConvertIso88591 =
    "encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to iso-8859-1 --dry-run";

inline constexpr std::string_view kExampleConvertLatin1 =
    "encx convert samples/fixtures/tree/src/main.cpp --from latin-1 --to utf-8 --dry-run";

inline constexpr std::string_view kExampleConvertCp932 =
    "encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to cp932 --dry-run";

inline constexpr std::string_view kExampleConvertWindows1252 =
    "encx convert samples/fixtures/tree/src/main.cpp --from cp1252 --to utf-8 --dry-run";

inline constexpr std::string_view kExampleCompletionBash = "encx completion bash";

inline constexpr std::string_view kExampleMan = "encx man";

inline constexpr std::string_view kHelpFooter = R"(
示例：
  encx inspect samples/fixtures/tree/src/main.cpp
  encx newline samples/fixtures/tree/src/main.cpp --to crlf --dry-run
  encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to utf-8-bom --dry-run --json
  encx find samples/fixtures/tree
  encx find --json --not utf-8 samples/fixtures/tree/src/main.cpp
  encx find --not gbk samples/fixtures/tree/src/main.cpp
  encx inspect --control-characters samples/fixtures/tree/src/main.cpp
  encx find --exclude "*.bin" samples/fixtures/tree
  encx inspect -
  encx convert - --to utf-8-bom --dry-run
  encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to gb18030 --dry-run
  encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to utf-8-bom --backup --dry-run
  encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to iso-8859-1 --dry-run
  encx convert samples/fixtures/tree/src/main.cpp --from latin-1 --to utf-8 --dry-run
  encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to cp932 --dry-run
  encx convert samples/fixtures/tree/src/main.cpp --from cp1252 --to utf-8 --dry-run
  encx completion bash
  encx man

显式转换：
  convert 另接受 iso-8859-1、shift-jis、cp932（ms932）、windows-1252（cp1252）。
  ASCII 大小写不敏感；检测 / auto / find / expect / newline 白名单不变。
  CP932 不等于 Shift_JIS，Windows-1252 不等于 ISO-8859-1；映射由链接的 iconv 后端决定。
  非法字节、不可逆或非精确往返退出 3；Windows-1252 的 81/8D/8F/90/9D 明确拒绝。
  整份编解码成功才输出或写回，不接受任意 iconv 名、不保证全部 Windows 有效字节。

退出码：
  0 成功
  1 一般性失败 / 结果为否（find 命中、expect 不匹配、部分失败）
  2 用法错误
  3 输入无效
  4 资源不存在
  5 权限不足
  124 超时（预留）
)";

}  // namespace encx::cli
