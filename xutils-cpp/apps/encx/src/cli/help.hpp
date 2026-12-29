#pragma once

#include <string_view>

namespace encx::cli {

inline constexpr std::string_view kHelpDescription = R"(检查文本编码和换行。直接传入文件只会读取内容。

示例（准备一个 UTF-8 文本文件 README.txt）
  encx README.txt
  encx --expect-encoding utf-8 README.txt

只读清单：--files0-from 文件或 -，每个 UTF-8 路径以 NUL 结束，不能混用位置路径。
单项不含 NUL 最多 96 KiB，整单含 NUL 最多 16 MiB、100000 项。超限返回 3，请按完整记录拆批。
分别看 BOM、Newline 和 Basis。仅含 ASCII 字节只说明兼容 UTF-8，不能确定来源编码。
检查结果与预期不符时退出 1。疑似换行差异可先用 newline --help 查看预览方法。
convert 和 newline 默认会改写文件，请先用 --dry-run 预览。)";

inline constexpr std::string_view kExampleCompletionBash = "encx completion bash";

inline constexpr std::string_view kExampleMan = "encx man";

inline std::string_view help_examples(std::string_view command) {
    if (command == "inspect") return R"(
示例（README.txt 为待检查的文本文件）：
  encx inspect README.txt
  encx inspect --expect-encoding utf-8 README.txt
  encx inspect -
  encx inspect --files0-from paths.bin --json

paths.bin 是以 NUL 分隔并终止的 UTF-8 路径清单。文件和目录只读检查；目录默认递归，单独 - 从标准输入读取。
--expect-encoding / --expect-newline 不符合预期时退出 1。
Basis 说明编码判定依据（JSON 为 encoding_basis）。纯 ASCII 和空文件仍按 UTF-8 比较。
BOM 标记不能保证正文有效。换行格式独立判断，转码前请核对来源。
常用输出选项：--json 输出 JSON；-q 仅结果；-v 显示详细诊断。
)";
    if (command == "find") return R"(
示例（src 为待检查的目录）：
  encx find src
  encx find --files0-from paths.bin --json
  encx find --not utf-8 --exclude "*.bin" src

paths.bin 是以 NUL 分隔并终止的 UTF-8 路径清单。默认列出非 UTF-8 文件；发现匹配文件退出 1，没有匹配退出 0。
目录默认递归，不跟随目录链接。--json 输出完整检查结果。
)";
    if (command == "convert") return R"(
示例（请使用 UTF-8 文件副本，第二条会改写文件并创建 .bak）
  encx convert README.txt --from utf-8 --to utf-8-bom --dry-run
  encx convert README.txt --from utf-8 --to utf-8-bom --backup

默认就地改写；先用 --dry-run 预览，--backup 在改写前保存原字节到 .bak。
--backup 不覆盖旧备份。预检发现已有 .bak 或批内路径冲突，整批不写入，预览也返回 3。
先把旧备份移到输入目录外。执行中出现同名备份时保留该原件，已完成项不回滚。
单独 - 从标准输入读取并把转换结果写到标准输出，不支持 --backup。
显式编码另支持 iso-8859-1、shift-jis、cp932（ms932）、windows-1252（cp1252）。
CP932 与 Shift_JIS、Windows-1252 与 ISO-8859-1 分别处理，不能混用。
非法字节或不能精确往返的转换返回 3，转换失败不写回原文件。
完整编码范围和限制见 encx man；--json 返回转换报告。
)";
    if (command == "newline") return R"(
示例（请使用文本副本，第二条会改写文件并创建 .bak）
  encx newline README.txt --to lf --dry-run
  encx newline README.txt --to lf --backup

默认就地改写；--dry-run 只预览，--backup 改写前保存原字节到 .bak。
自动识别为 UTF-8 with BOM 时，换行改写保留 BOM。若还要转码，请另用新副本，保留第一步备份。
--backup 不覆盖旧备份。预检发现已有 .bak 或批内路径冲突，整批不写入，预览也返回 3。
先把旧备份移到输入目录外。执行中出现同名备份时保留该原件，已完成项不回滚。
保持原编码，目标换行可选 lf、crlf 或 cr。单独 - 作为标准输入输出过滤器。
--json 返回处理报告，不与标准输入过滤器的转换内容混合输出。
)";
    if (command == "completion") return R"(
示例：
  encx completion bash
  encx completion pwsh

生成补全脚本，支持 bash、zsh 和 pwsh。将输出保存后在对应 shell 中加载。
)";
    if (command == "man") return R"(
示例（第二条会创建或覆盖 encx.1）
  encx man
  encx man > encx.1

输出完整手册。安装了 man 的系统可用 man ./encx.1 阅读保存的文件。
)";
    return R"(
默认检查（只读）：
  encx [选项] 文件或目录...
  --expect-encoding 编码    检查编码是否符合预期
  --expect-newline 换行     检查换行是否符合预期
  --exclude 模式           排除匹配路径，可重复
  --control-characters     报告控制字符

目录默认递归；单独 - 从标准输入读取。用 encx -- inspect 检查名为 inspect 的文件。
转换和改写必须明确使用 convert 或 newline；详细用法见 encx <命令> -h。
)";
}

}  // namespace encx::cli
