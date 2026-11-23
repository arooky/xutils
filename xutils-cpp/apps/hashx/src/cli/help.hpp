#pragma once

#include <string_view>

namespace hashx::cli {

// --help 一句话定位、USAGE、§2.9 示例、退出码表。测试只做子串断言。
inline constexpr std::string_view kHelpDescription =
    "计算文件摘要，比较内容，或生成目录清单并核对变化。直接传入文件即可计算 SHA-256。";

inline constexpr std::string_view kExampleHash =
    "hashx hash samples/fixtures/tree/src/main.cpp";

inline constexpr std::string_view kExampleHashJson =
    "hashx hash --json samples/fixtures/tree/src/main.cpp";

inline constexpr std::string_view kExampleCompare =
    "hashx compare samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp";

inline constexpr std::string_view kExampleCompareFast =
    "hashx compare --fast samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md";

inline constexpr std::string_view kExampleGnuVerify = "hashx verify sums.txt";

inline constexpr std::string_view kExampleVerifyStrict = "hashx verify --strict tree.hashes.json";

inline constexpr std::string_view kExampleManifestFollow = "hashx manifest --follow samples/fixtures/links";

inline constexpr std::string_view kExampleDuplicates = "hashx duplicates samples/fixtures/tree";

inline constexpr std::string_view kExampleDuplicatesQuick = "hashx duplicates --quick samples/fixtures/tree";

inline constexpr std::string_view kExampleDiff = "hashx diff samples/fixtures/tree samples/fixtures/tree";

inline constexpr std::string_view kExampleDiffChanged = "hashx diff left-tree right-tree";

inline constexpr std::string_view kExampleHashBlake3 =
    "hashx hash --algorithm blake3 samples/fixtures/tree/src/main.cpp";

inline constexpr std::string_view kExampleManifestExclude =
    R"(hashx manifest --exclude "docs" samples/fixtures/tree)";

inline constexpr std::string_view kExampleDuplicatesExclude =
    R"(hashx duplicates --exclude "build" samples/fixtures/tree)";

inline constexpr std::string_view kExampleDiffExclude =
    R"(hashx diff --exclude "docs" samples/fixtures/tree samples/fixtures/tree)";

inline constexpr std::string_view kExampleVerifyExclude =
    R"(hashx verify --strict --exclude "*.bin" tree.hashes.json)";

inline constexpr std::string_view kExampleVerifyStdin =
    "hashx manifest samples/fixtures/tree --json | hashx verify -";

inline constexpr std::string_view kExampleHashFilesFrom = "hashx hash --files-from paths.txt";

inline constexpr std::string_view kExampleHashFilesFromStdin =
    "echo samples/fixtures/tree/src/main.cpp | hashx hash --files-from -";

inline constexpr std::string_view kExampleHashFiles0From = "hashx hash --files0-from paths0.txt";

inline constexpr std::string_view kExampleHashFiles0FromStdin =
    "printf '%s\\0' samples/fixtures/tree/src/main.cpp | hashx hash --files0-from -";

inline constexpr std::string_view kExampleCompletion = "hashx completion bash";
inline constexpr std::string_view kExampleMan = "hashx man";
inline constexpr std::string_view kExampleProgress =
    "hashx hash --progress samples/fixtures/tree/src/main.cpp";

inline constexpr std::string_view kHelpUsageCommand =
    "用法错误且 --json：command 为已识别的子命令；尚未识别子命令时为 hashx。result 为 null，不读取文件。";

inline constexpr std::string_view kHelpFooter = R"(
示例：
  hashx samples/fixtures/tree/src/main.cpp
  hashx -q samples/fixtures/tree/src/main.cpp
  hashx manifest samples/fixtures/tree --json | hashx verify -
  hashx compare samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md

常用选项：--algorithm 选择算法；-q 只输出摘要；--json 输出 JSON。
用 - 读取标准输入内容；--files-from/--files0-from 从清单批量读取路径。
文件名与操作同名时用 --，例如 hashx -- hash。比较/核对：0 相同或通过，1 不同或未通过。
更多用法：hashx <操作> --help；完整手册：hashx man。
)";

inline std::string_view help_examples(std::string_view command) {
    if (command == "completion") return R"(
示例：
  hashx completion bash
  hashx completion pwsh

将结果保存到对应 shell 的补全配置中即可启用；此命令不修改你的 shell 配置。
)";
    if (command == "man") return R"(
示例：
  hashx man
  hashx man --help

输出完整手册，可重定向保存为 hashx.1 后用 man 阅读。
)";
    if (command == "hash") return R"(
示例：
  hashx hash samples/fixtures/tree/src/main.cpp
  hashx hash -

缺省 SHA-256；多个文件各输出一行，读取失败的文件报告错误，其余文件继续处理。
用 --files-from 逐行读取路径，--files0-from 按 NUL 分隔读取；-q 只输出摘要。
完整边界与退出码见 hashx man。
)";
    if (command == "compare") return R"(
示例：
  hashx compare samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
  hashx compare --fast samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md

退出 0 表示内容相同，1 表示不同；--fast 在大小不同的情况下直接返回不同。
)";
    if (command == "manifest") return R"(
示例：
  hashx manifest samples/fixtures/tree --json
  hashx manifest --exclude "docs" samples/fixtures/tree

缺省不进入目录链接；--follow 允许进入并防止循环。结果输出到标准输出，可用重定向保存。
)";
    if (command == "verify") return R"(
示例：
  hashx manifest samples/fixtures/tree --json | hashx verify -
  hashx manifest samples/fixtures/tree --json | hashx verify --strict -

退出 0 表示核对通过，1 表示不一致或存在读取失败。--strict 还检查未收录文件；--root 指定核对目录。
)";
    if (command == "duplicates") return R"(
示例：
  hashx duplicates samples/fixtures/tree
  hashx duplicates --quick --exclude "docs" samples/fixtures/tree

只列出内容相同的文件，不删除文件。--quick 先按大小分组，再比较可能重复的文件。
)";
    if (command == "diff") return R"(
示例：
  hashx diff samples/fixtures/tree samples/fixtures/tree
  hashx diff --exclude "docs" samples/fixtures/tree samples/fixtures/tree

按相对路径与内容报告新增、删除和变化；退出 0 表示相同，1 表示不同。
)";
    return kHelpFooter;
}

}  // namespace hashx::cli
