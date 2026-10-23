# samples —— 统一测试夹具环境

本目录是 xutils [三层测试体系](../docs/conventions.md)（`docs/conventions.md` §6.1）中**第三层**的夹具来源：

| 层 | 形态 | 位置 |
|----|------|------|
| 第一层 | 单元测试（纯函数） | 各语言线 `tests/` |
| 第二层 | golden/snapshot 命令级测试 | 各语言线 `tests/` / `testdata/` |
| **第三层** | **smoke 探索测试 + 手工演示** | **`samples/` + `scripts/smoke.ps1`** |

`samples/fixtures/` 是一棵**可浏览的共享样本树**：人工试用工具、录演示、AI 会话验收和 `scripts/smoke.ps1` 共用同一批夹具。它**不是 CI 门禁**；前两层测试仍各自在临时目录里自建数据，互不依赖这里。

夹具全部由 `samples/generate.ps1` **幂等生成**，内容均为合成数据，不手工维护、不进版本库（根 `.gitignore` 已忽略 `samples/fixtures/`）。

## 快速使用

```powershell
pwsh samples/generate.ps1                          # 全量重建 samples/fixtures/
pwsh samples/generate.ps1 -List                    # 列出场景、目录、面向工具与用途
pwsh samples/generate.ps1 -Scenario text,binary    # 只重建指定场景，其余场景保持不变
pwsh samples/generate.ps1 -OutputRoot $env:TEMP/xutils-fixtures-a   # 生成到隔离根
pwsh samples/generate.ps1 -OutputRoot $env:TEMP/xutils-fixtures-a -Clean   # 删除该夹具根
```

| 参数 | 说明 |
|------|------|
| `-OutputRoot` | 输出根，默认 `samples/fixtures`；可指向仓库外的临时目录 |
| `-Scenario` | `all`（默认）或下表中的一个/多个场景名 |
| `-Clean` | 删除输出根（同样受安全检查约束）后退出 |
| `-List` | 只打印场景清单，不写盘 |

要求 PowerShell 7+；Windows、Linux、macOS 均可运行（`git` 场景需要 PATH 中有 git）。

## 场景清单

| 场景 | 目录 | 主要面向 | 内容 |
|------|------|----------|------|
| `tree` | `tree/` | pathx、sizex、linex、diffline、newerx、hashx、headx、encx、watchfile | 模拟 C++ 项目的深层目录树（最深 `src/core/engine/parser/lexer`），含 `.cpp/.hpp/.md/.tar.gz` |
| `names` | `names/` | pathx、sizex、hashx | 空格、尾随空格、中文、Unicode 重音、emoji、多扩展名、`Main.TXT` 大小写、点开头文件、`dir with space/子目录/` |
| `links` | `links/` | pathx、sizex、emptyx、hashx | `real-target/` 及指向它的 junction（仅 Windows）、目录 symlink、文件 symlink；symlink 用相对目标 |
| `bin` | `bin/`、`env-snapshot.json` | whichx | `bin1/` `bin2/` 同名 `hellox` 家族制造 PATH 影子；`bin1/onlyx`；`--env` 快照 |
| `json` | `json/` | jsoncheck | 合法对象/数组、语法错误、Unicode、CRLF、compact、重复键 |
| `kv` | `kv/` | kvx | `.env`（重复键、中文值、CRLF）、INI `[section]`、TOML 子集、dev/prod 对照 |
| `envx` | `envx/` | envx | `--file` 用 `.env`：注释、空行、空值 |
| `logx` | `logx/` | logx | RFC3339 级别日志、续行、中文、多文件交错、CRLF、相对时间窗 `recent.log` |
| `text` | `text/` | encx、linex、diffline、headx、hashx | UTF-8 / UTF-8 BOM / UTF-16 LE·BE BOM / GB18030 / Latin-1 / 非法 UTF-8；LF / CRLF / 纯 CR / 混合换行 / 无末尾换行；空文件、纯空白、10 万字符长行、1 万行、含 NUL；diff 左右样本 |
| `binary` | `binary/` | headx、hashx | 最小 PNG、固定时间戳 zip、gzip、ELF64 头、Mach-O arm64、空/带段 WASM、VP8X WebP、BMP 及截断 BMP、BigTIFF、PDF 头、4 KiB 确定性伪随机 |
| `empty` | `empty/` | emptyx、sizex | 空文件、空目录、嵌套空目录、只含空文件的目录、纯空白文件、非空对照 |
| `sizes` | `sizes/` | sizex、hashx | 0 / 1 / 1023 / 1024 / 1 MiB / 嵌套 4096 字节（合计 1054720），及指向 1024 字节文件的硬链接 |
| `times` | `times/` | newerx、recentx | 固定 mtime（2020-01-01、2024-06-15、嵌套 2021-03-01）与相对 mtime（2 小时前、5 分钟前、1 天后） |
| `git` | `git/repo/` | gitrecent、gitwhy | 隔离配置的小仓库：`main` 上 3 个固定日期提交（HEAD 稳定）；工作区含已修改、未跟踪、被忽略文件 |

## 标记与清单

每个输出根都会写两份元数据：

- `.xutils-fixtures`：标记文件，表明该目录由生成器拥有。生成器只清理带此标记的目录。
- `manifest.json`：机器可读清单。字段有 `schema`、`generator`、`generated_at`、`output_root`、`platform`（`os`、`path_separator`）、`capabilities`（`junction`、`symlink_dir`、`symlink_file`、`hardlink`、`git` 是否创建成功）和 `scenarios[]`（`name`、`paths`、`tools`、`purpose`、`status`、`entries`、`notes`、`generated_at`）。

能力创建失败时生成流程不会中断：建不了 symlink / 硬链接（例如没开开发者模式），该场景的 `status` 记为 `partial`；没有 git，`git` 场景记为 `skipped`。原因都写在 `notes` 里。smoke 脚本按夹具文件是否存在，把依赖它们的用例标为 `SKIP`。只重建部分场景（`-Scenario`）时，清单中其余场景的记录会被保留。

## 安全规则

生成器在任何删除之前先校验输出根，以下情况一律拒绝并以退出码 1 结束，不动任何数据：

- 文件系统根、仓库根、`$HOME`、系统临时目录本身，以及它们的任一祖先目录
- 仓库内除默认 `samples/fixtures` 以外的任何路径
- 输出根本身是链接（junction / symlink），或是一个已存在的文件
- 已存在、非空且没有 `.xutils-fixtures` 标记的目录（默认根对旧版生成物放行）

删除时不跟随链接：链接只摘除链接本身，绝不进入目标目录。只读文件（如 git 对象）会先去掉只读位再删除。

## 生成约定

- 文本夹具统一写 UTF-8 无 BOM、LF 换行，不受 `core.autocrlf` 影响；需要 CRLF / CR / BOM / 其他编码的样本是按字节精确写入的。
- 二进制与 git 夹具是确定性的：重复生成时文件哈希与 git HEAD 不变。
- **相对时间夹具会随时间失效**：`logx/recent.log` 和 `times/relative-*` 基于生成时刻计算。跨天复用前请重新生成（`-Scenario logx,times`）。
- `env-snapshot.json` 和 `manifest.json` 写入的是生成时的绝对路径，换机器、换盘符或换输出根后必须重新生成。
- Unix 上 `bin/` 的 `hellox` / `onlyx` 是带可执行位的 shell 脚本；Windows 上 `.exe` 优先复制系统小体积 PE，让 whichx `--trace` / `--probe-version` 能读到真实数据。
- NTFS 大小写不敏感，因此 `names/` 只放 `Main.TXT`，查询时用小写 `main.txt` 验证真实大小写还原。

## 与 smoke 配合

```powershell
pwsh scripts/smoke.ps1                                   # 使用 samples/fixtures
pwsh scripts/smoke.ps1 -Tool pathx                       # 只跑 pathx
pwsh scripts/smoke.ps1 -Build -Generate                  # 先构建，再重建夹具，然后跑
pwsh scripts/smoke.ps1 -Generate -FixturesRoot $env:TEMP/xutils-fixtures-run1   # 隔离夹具根
pwsh scripts/smoke.ps1 -Json                             # 另存 scripts/smoke-report.json（不提交）
```

- `-FixturesRoot` 让 smoke 读取（配合 `-Generate` 时生成到）指定根。**并行会话或多个 worktree 同时跑 smoke 时，各自用仓库外的独立根**，避免互相重建对方正在读的夹具。
- 夹具缺失时脚本会提示对应的 `generate.ps1 -OutputRoot` 命令（或加 `-Generate` 自动生成）。
- 输出为对齐表格：`结果 / 用例 / 期望 / 实际 / 命令行 / 摘要`。有失配时脚本以退出码 1 结束。
- 少数用例的期望值是多值（如 `whichx path` 期望 `0|1`），因为结果取决于宿主机 PATH，只记录实际值、不判失败。

## 什么时候不用这里

单元测试和 golden 测试需要可并行、可破坏的数据时，应在测试自己的临时目录里构造，不要读写 `samples/fixtures/`。这里的夹具服务于“人能看、能手动敲命令”的场景，以及 smoke 的端到端验收。
