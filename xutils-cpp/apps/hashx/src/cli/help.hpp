#pragma once

#include <string_view>

namespace hashx::cli {

// --help 一句话定位、USAGE、§2.9 示例、退出码表。测试只做子串断言。
inline constexpr std::string_view kHelpDescription = R"(用可信清单核对下载文件，计算摘要或比较本地副本。

把可信的 SHA256SUMS 和清单中的文件放在当前目录。
示例：
  hashx verify --root . SHA256SUMS
  hashx verify --root . -v SHA256SUMS
逐项显示 OK 或 FAILED。全部通过返回 0，核对未通过返回 1。
内容相符不能证明来源可信。用 -v 查原因，--json 查逐项状态。

只算摘要或比较副本时，准备 before.txt 和它的副本 copy.txt。
  hashx before.txt
  hashx -q before.txt
  hashx compare before.txt copy.txt

默认显示摘要和文件名。-q 只显示摘要。比较相同退出 0，不同退出 1。)";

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
核对目录（准备一个含文件的 demo 目录）
  hashx manifest demo --json | hashx verify -

常用选项：--algorithm 选择算法；-q 只输出摘要；--json 输出 JSON。
用 - 读取标准输入内容；--files-from/--files0-from 从清单批量读取路径。
--files0-from 要求非空清单，每项都须以 NUL 结尾。请先确认上游成功。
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
准备 before.txt。第二条从标准输入读取，使用管道传入内容。
示例：
  hashx hash before.txt
  hashx hash -

缺省 SHA-256；多个文件各输出一行，读取失败的文件报告错误，其余文件继续处理。
用 --files-from 逐行读取路径，--files0-from 按 NUL 分隔读取；-q 只输出摘要。
--files0-from 遇到零字节清单、空项或末项缺 NUL 时整批拒绝，返回 3。
请先确认上游成功。若没有找到文件，可跳过本次计算。
完整边界与退出码见 hashx man。
)";
    if (command == "compare") return R"(
准备 before.txt 和改过内容的副本 changed.txt。
示例：
  hashx compare before.txt before.txt
  hashx compare --fast before.txt changed.txt

退出 0 表示内容相同，1 表示不同；--fast 在大小不同的情况下直接返回不同。
)";
    if (command == "manifest") return R"(
准备一个含文件的 demo 目录。
示例：
  hashx manifest demo --json
  hashx manifest --exclude "docs" demo
  hashx manifest --directories demo --json

--directories 把空目录和中间目录一起写入 v2 清单，保存结构时请用 --json。
--json 要求根路径和写入清单的路径均为合法 UTF-8，否则返回 3。只保存成功生成的清单。
缺省不进入目录链接；--follow 允许进入并防止循环。结果输出到标准输出，可用重定向保存。
)";
    if (command == "verify") return R"(
先从可信渠道取得 SHA256SUMS。每行写 SHA-256 摘要、两个空格和文件名。
示例：
  hashx verify --root . SHA256SUMS
  hashx verify --root . --json SHA256SUMS
--root 指定相对路径的起点，不限制绝对路径。请先核对清单中的路径。
GNU 行的文件名不能含 NUL，Windows 还要求合法 UTF-8。违反时整份清单返回 3。
逐项结果见 result.files，mismatch 表示不符，missing 表示缺失。

另准备一个含文件的 demo 目录，下面会生成清单并立即核对。
  hashx manifest demo --json | hashx verify -
  hashx manifest demo --json | hashx verify --strict -
  hashx manifest --directories demo --json | hashx verify --strict -

退出 0 表示核对通过，1 表示不一致或扫描不完整。JSON 中声明的大小也会核对。
--strict 检查未收录文件，v2 同时检查目录。--root 指定核对目录。严格核对时根目录不存在返回 4，无权列举返回 5。
)";
    if (command == "duplicates") return R"(
在 demo 目录中放入两个内容相同的文件。
示例：
  hashx duplicates demo
  hashx duplicates --quick --exclude "docs" demo

只列出内容相同的文件，不删除文件。--quick 先按大小分组，再比较可能重复的文件。
)";
    if (command == "diff") return R"(
准备 demo 和它的副本 backup，将两次 manifest --json 输出分别保存为 before.json 和 after.json。
示例：
  hashx diff demo backup
  hashx diff --exclude "docs" demo backup
  hashx diff --manifests --renames before.json after.json

按相对路径与内容报告新增、删除和变化；退出 0 表示相同，1 表示不同。
--manifests 只读两份同格式同算法清单。--renames 列出同摘要、同大小的候选，无法确认实际改名。
)";
    return kHelpFooter;
}

}  // namespace hashx::cli
