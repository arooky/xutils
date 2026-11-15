#pragma once

#include <string_view>

namespace hashx::cli {

// --help 一句话定位、USAGE、§2.9 示例、退出码表。测试只做子串断言。
inline constexpr std::string_view kHelpDescription =
    "hashx — 文件哈希与目录清单工具。只读，不创建、不覆盖、不删除任何文件。";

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
  hashx hash samples/fixtures/tree/src/main.cpp
  hashx compare samples/fixtures/tree/src/main.cpp samples/fixtures/tree/src/main.cpp
  hashx hash --json samples/fixtures/tree/src/main.cpp
  hashx manifest samples/fixtures/tree --json
  hashx verify tree.hashes.json
  hashx verify sums.txt
  hashx compare --fast samples/fixtures/tree/src/main.cpp samples/fixtures/tree/docs/README.md
  hashx verify --strict tree.hashes.json
  hashx manifest --follow samples/fixtures/links
  hashx duplicates samples/fixtures/tree
  hashx duplicates --quick samples/fixtures/tree
  hashx diff samples/fixtures/tree samples/fixtures/tree
  hashx diff left-tree right-tree
  hashx hash --algorithm blake3 samples/fixtures/tree/src/main.cpp
  hashx manifest --exclude "docs" samples/fixtures/tree
  hashx duplicates --exclude "build" samples/fixtures/tree
  hashx diff --exclude "docs" samples/fixtures/tree samples/fixtures/tree
  hashx verify --strict --exclude "*.bin" tree.hashes.json
  hashx manifest samples/fixtures/tree --json | hashx verify -
  hashx hash --files-from paths.txt
  echo samples/fixtures/tree/src/main.cpp | hashx hash --files-from -
  hashx hash --files0-from paths0.txt
  printf '%s\0' samples/fixtures/tree/src/main.cpp | hashx hash --files0-from -
  hashx completion bash
  hashx man
  hashx hash --progress samples/fixtures/tree/src/main.cpp

--progress：仅六个数据命令；stderr 为 TTY 且非 quiet 时单行显示，至多 10Hz；可与 --json 同用。
stdin 总量未知时仅显示已读字节；结束及其他诊断前清行。completion/man 只输出静态 LF 文本，不支持 --json。

用法错误且 --json：command 为已识别的子命令；尚未识别子命令时为 hashx。result 为 null，不读取文件。

退出码：
  0 成功
  1 一般性失败 / 结果为否（比较不等、核对未通过、部分失败）
  2 用法错误
  3 输入无效
  4 资源不存在
  5 权限不足
  124 超时（预留）
)";

}  // namespace hashx::cli
