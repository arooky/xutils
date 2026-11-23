#pragma once
#include <string_view>
namespace headx::cli {
inline constexpr std::string_view kHelpDescription = "查看文件真实类型和头部结构，可列出压缩包条目或可执行文件的链接信息。";
inline constexpr std::string_view kExampleText = "headx samples/fixtures/tree/docs/README.md";
inline constexpr std::string_view kExampleJson = "headx --json samples/fixtures/tree/src/main.cpp";
inline constexpr std::string_view kExampleEntries = "headx --entries samples/fixtures/binary/two-entries.zip";
inline constexpr std::string_view kExampleChunks = "headx --chunks samples/fixtures/binary/minimal.png";
inline constexpr std::string_view kExampleSections = "headx --sections --custom-names samples/fixtures/binary/sections.wasm";
inline constexpr std::string_view kExampleCompletionBash = "headx completion bash";
inline constexpr std::string_view kExampleMan = "headx man";
inline constexpr std::string_view kHelpFooter = R"(
示例：
  headx samples/fixtures/tree/docs/README.md
  headx --json samples/fixtures/tree/src/main.cpp
  headx --entries samples/fixtures/binary/two-entries.zip
  headx --chunks samples/fixtures/binary/minimal.png
  headx --sections --custom-names samples/fixtures/binary/sections.wasm

常用选项：-q 只输出类型；--hex N 预览头部字节；--json 输出 JSON。
可同时传入多个文件；用 - 读取标准输入；某个文件失败后继续查看其余文件。
只读取文件，不解压或执行。更多边界：headx man；补全：headx completion --help。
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
