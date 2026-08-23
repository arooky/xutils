# samples —— 第三层测试夹具

本目录是 xutils [三层测试体系](../docs/conventions.md)（`docs/conventions.md` §6.1）中**第三层**的夹具来源：

| 层 | 形态 | 位置 |
|----|------|------|
| 第一层 | 单元测试（纯函数） | `xutils-dotnet/tests/*` |
| 第二层 | golden/snapshot 命令级测试 | `xutils-dotnet/tests/*` |
| **第三层** | **smoke 探索测试** | **`samples/` + `scripts/smoke.ps1`** |

第三层的定位是**人工探索 + AI 验收共用的夹具**：在真实文件系统上跑典型选项组合，打表展示每次调用的退出码与输出摘要，供人眼审查行为是否符合直觉，也供 AI 会话快速验收一次改动。它**不是 CI 门禁**（门禁是前两层），但脚本会把实际退出码与期望退出码对照并在有失配时以退出码 1 结束，方便自动化会话一眼看出回归。

夹具全部由 `samples/generate.ps1` **幂等生成**，不手工维护、不进版本库（已被根 `.gitignore` 忽略）：随时可以删掉整个 `samples/fixtures/` 再重建。

## 目录结构

```
samples/
├── README.md            # 本文件
├── generate.ps1         # 幂等夹具生成脚本
└── fixtures/            # 生成物（gitignore，不提交）
    ├── tree/            # 深层嵌套目录树
    ├── names/           # 特殊文件名
    ├── links/           # symlink 与 junction
    ├── bin/             # whichx 用假命令 stub（bin1/ bin2/ 同名影子）
    └── env-snapshot.json# whichx --env 环境快照（绝对路径，生成时动态写入）
```

## 各类夹具的设计意图

### `fixtures/tree/` —— 深层嵌套目录树

模拟一个真实感的 C++ 项目布局：`src/core/engine/parser/lexer/`（自 `tree/` 起 5 层）、`docs/api/v1/reference/`、`build/Debug/obj/x64/artifacts/`，内含 `.cpp` / `.hpp` / `.md` / `.tar.gz` 文件。

覆盖意图：

- `pathx normalize`：`tree/src/../docs/./README.md` 这类含 `.` 与 `..` 的真实长路径
- `pathx relative`：`src/core` → `docs/api/v1` 的跨子树相对化（需要多级 `..` 上溯）
- `pathx split` / `basename`：`app.tar.gz` 的多扩展名拆分与 `--strip` 去后缀
- `pathx absolute` / `isabs`：深层路径的绝对化与绝对性判定

### `fixtures/names/` —— 特殊文件名

含空格（`with space.txt`、`trailing space .txt`、`dir with space/子目录/`）、中文（`中文文件名.txt`）、Unicode 重音与 emoji（`café-naïve.md`、`emoji-🚀-file.txt`）、多扩展名（`archive.tar.gz`、`nested.archive.tar.bz2`）、大小写对照（`Main.TXT`）、点开头（`.hidden-dotfile`）。

覆盖意图：

- `pathx quote --shell bash|powershell|cmd`：含空格路径的引用形态
- `pathx uri`：非 ASCII 与空格的百分号编码（`%20`）
- `pathx split`：Unicode 文件名下的 stem/extension 拆分
- `pathx resolve` 的真实大小写还原：NTFS 大小写不敏感，无法同时放 `Main.TXT` 与 `main.txt`，因此只放 `Main.TXT`，**用小写 `main.txt` 去查询**即可验证 resolve 是否还原出磁盘上的真实大小写（同理可对照 `same --ci` 的词法忽略大小写行为）

### `fixtures/links/` —— symlink 与 junction

- `real-target/`（含 `payload.txt` 与 `nested/deep.txt`）：链接的真实目标
- `junction-to-target` → `real-target`：用 `New-Item -ItemType Junction` 创建，**普通用户权限即可**（仅目录可用）
- `symlink-to-target` → `real-target`（目录 symlink）、`symlink-to-file.txt` → `real-target/payload.txt`（文件 symlink）：需要管理员权限或已开启 Windows 开发者模式；**创建失败时生成脚本只打印警告并跳过，不中断**，`scripts/smoke.ps1` 会把依赖它们的用例标记为 `SKIP`

覆盖意图：`pathx resolve`（穿透链接、`-P` / `-L` 顺序差异）、`pathx same --physical`（链接与真实目标判为同一文件身份）。

### `fixtures/bin/` —— whichx 用假命令 stub

`bin1/` 与 `bin2/` 各放一套同名 stub：`hellox.exe`、`hellox.cmd`、`hellox.ps1` 与无扩展名的 `hellox`；`bin1/` 另有独有的 `onlyx.exe`。

- 同名 stub 分居两目录，制造 **PATH 影子重名**：配合 `--env` 快照（把两个目录都写进 `path`），`whichx resolve hellox --all` 会给出 `selected` 与 `shadowed by 1` 的完整候选清单
- `hellox.exe` 优先从系统复制一个体积很小的真实可执行文件（`hostname.exe` / `whoami.exe` / `where.exe` 之一），使 `--trace`（PE 类型判定）与 `--probe-version`（读 VERSIONINFO）有真实数据可读；系统上都找不到时退化为文本占位，**whichx 只探测不执行**，命中判定不受影响
- 无扩展名的 `hellox` 不在 PATHEXT 中，用于观察 whichx 在 Windows 下的候选筛选口径
- 根 `.gitignore` 忽略 `*.exe`，这里无妨：整个 `fixtures/` 都是生成物，本就不提交

### `fixtures/env-snapshot.json` —— whichx `--env` 环境快照

只含 whichx 认识的两个字段（见 `src/Whichx/EnvSnapshot.cs`）：

```json
{
  "path": "<bin1 绝对路径>;<bin2 绝对路径>",
  "pathext": ".COM;.EXE;.BAT;.CMD;.PS1"
}
```

`path` 在生成时按当前仓库位置动态写入绝对路径，因此**换机器 / 换盘符后必须重新生成**，不能跨机器复用。有了它，`whichx resolve` / `whichx path` 的结果不再依赖宿主机 PATH，用例可稳定断言。

## 如何生成夹具

```powershell
pwsh samples/generate.ps1
```

- 幂等：每次运行先清空 `samples/fixtures/` 再重建（junction / symlink 先单独摘链再删，避免误跟随进目标目录）
- 结尾打印生成摘要表（各类夹具的内容与状态，含 symlink 因权限跳过的提示）
- 要求 PowerShell 7+

## 如何运行 smoke

```powershell
pwsh scripts/smoke.ps1                       # 跑 pathx + whichx 全部用例
pwsh scripts/smoke.ps1 -Tool pathx           # 只跑 pathx
pwsh scripts/smoke.ps1 -Build -Generate      # 先 dotnet build，再重建夹具，然后跑
pwsh scripts/smoke.ps1 -Json                 # 另存 scripts/smoke-report.json（不提交）
```

- 工具定位顺序：`xutils-dotnet/src/<Tool>/bin/Debug/net10.0/<tool>.exe` → `bin/Release/net10.0/<tool>.exe`；都没有时提示先运行
  `dotnet build C:\src\xutils\xutils-dotnet\XUtils.slnx`（或加 `-Build` 开关自动构建）
- 夹具缺失时提示先运行 `samples/generate.ps1`（或加 `-Generate` 开关自动生成）
- 输出为对齐表格：`结果 / 用例 / 期望 / 实际 / 命令行 / 摘要`，PASS 绿、FAIL 红、SKIP 黄；颜色尊重 `NO_COLOR` 与非 TTY
- 末尾汇总 通过 / 失败 / 跳过 计数；有失败时脚本退出码 1，否则 0
- 少数用例的期望值写成多值（如 `whichx path` 期望 `0|1`），因为结果取决于宿主机 PATH 健康度——这类用例只记录实际值、不判失败，原因写在表格下方的“备注”区
