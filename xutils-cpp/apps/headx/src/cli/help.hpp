#pragma once

#include <string_view>

namespace headx::cli {

inline constexpr std::string_view kHelpDescription =
    "headx — 面向结构的文件头查看器。只读，不创建、不覆盖、不删除任何文件。";

inline constexpr std::string_view kExampleText = "headx samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kExampleJson = "headx --json samples/fixtures/tree/src/main.cpp";

inline constexpr std::string_view kExampleEntries = "headx --entries samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kExampleChunks = "headx --chunks samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kExamplePe = "headx --pe samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kExampleSections = "headx --sections samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kExampleLoadCommands = "headx --load-commands samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kExampleMachoLinks = "headx --macho-links samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kExampleCompletionBash = "headx completion bash";

inline constexpr std::string_view kExampleMan = "headx man";

inline constexpr std::string_view kExamplePeLinks = "headx --pe-links samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kExampleCustomNames =
    "headx --sections --custom-names samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kExampleHex = "headx --hex 16 samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kHelpFooter = R"(
示例：
  headx samples/fixtures/tree/docs/README.md
  headx --json samples/fixtures/tree/src/main.cpp
  headx --entries samples/fixtures/tree/docs/README.md
  headx --chunks samples/fixtures/tree/docs/README.md
  headx --pe samples/fixtures/tree/docs/README.md
  headx --sections samples/fixtures/tree/docs/README.md
  headx --load-commands samples/fixtures/tree/docs/README.md
  headx --macho-links samples/fixtures/tree/docs/README.md
  headx --pe-links samples/fixtures/tree/docs/README.md
  headx --sections --custom-names samples/fixtures/tree/docs/README.md
  headx --hex 16 samples/fixtures/tree/docs/README.md
  headx completion bash
  headx man

退出码：
  0 成功（含 unknown：已读头但未匹配已知格式）
  1 一般性失败 / 结果为否（部分失败、I/O 错误）
  2 用法错误
  3 输入无效（目录、对非 PE 使用 --pe 等）
  4 资源不存在
  5 权限不足
  124 超时（预留）
)";

}  // namespace headx::cli
