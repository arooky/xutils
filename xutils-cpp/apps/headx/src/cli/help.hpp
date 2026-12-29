#pragma once
#include <string_view>
namespace headx::cli {
inline constexpr std::string_view kHelpDescription = R"(根据文件头识别类型。只读取文件，不解压或执行。

示例（在当前目录准备一个含文件的 demo.zip）
  headx demo.zip
  headx --entries demo.zip
  headx --entries --diagnose demo.zip
  headx --json demo.zip

Kind 是识别出的类型。列出条目不代表压缩包完整。
默认隐藏原文和开头字节。--preview 会显示至多 8 字节和文本首行，可能包含敏感内容。)";
inline constexpr std::string_view kExampleText = "headx demo.zip";
inline constexpr std::string_view kExampleJson = "headx --json demo.zip";
inline constexpr std::string_view kExampleEntries = "headx --entries demo.zip";
inline constexpr std::string_view kExampleChunks = "headx --chunks image.png";
inline constexpr std::string_view kExampleSections = "headx --sections --custom-names module.wasm";
inline constexpr std::string_view kExampleCompletionBash = "headx completion bash";
inline constexpr std::string_view kExampleMan = "headx man";
inline constexpr std::string_view kHelpFooter = R"(
更多示例（分别准备 PNG 图片和 WASM 模块）
  headx --chunks image.png
  headx --sections --custom-names module.wasm
  headx --files0-from paths.bin --json

paths.bin 是 UTF-8 清单，每条路径都以 NUL 终止，不能同时给位置路径。
单项不含 NUL 最多 96 KiB，整单含 NUL 最多 16 MiB、100000 项。超限返回 3，请按完整记录拆批。
常用选项：-q 只输出类型；--hex N 预览头部字节；--json 输出 JSON。
可同时传入多个文件；用 - 读取标准输入；某个文件失败后继续查看其余文件。
更多边界：headx man；补全：headx completion --help。
)";
inline constexpr std::string_view kCompletionHelp = R"(生成 shell 的 Headx 参数和路径补全脚本。
用法：headx completion <bash|zsh|pwsh>
将输出保存到对应 shell 的补全配置；不读取业务文件。

示例：
  headx completion bash
  headx completion pwsh
)";
inline constexpr std::string_view kManHelp = R"(查看 Headx 的完整用法、格式范围和退出状态。
用法：headx man
输出 roff 手册，可保存后交给 man 阅读。

示例：
  headx man
  headx --no-color man
)";
}
