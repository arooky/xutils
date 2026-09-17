# pidofx — 按进程名列出匹配 PID

> 状态：v0.1 已发布 · 技术栈：C++（CMake + vcpkg，C++ 线第六个工具）· 版本目标：0.1.0 · 日期：2026-09-17
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> v0.1 落地 **按名查进程列表**（pidof / `pgrep -l` 现代版）。Windows 用 Toolhelp，Linux 用 `/proc/<pid>/comm`；禁止假装同一 syscall。只读，不杀进程。v0.1 不做 `--port`、不做 `--command-line` 全家桶。
> 与 proctree 分界：proctree 出树（已有 `--name` 出子树）；pidofx 出扁平 PID 列表，不复制成第二棵树。

## 1. 一句话定位

pidofx 按进程名列出本次快照里匹配的 PID（可选附名称）；**只读，不杀进程、不改优先级、不组树**。

核心边界（防止功能膨胀）：

- 只做「枚举进程 + 按名过滤 + 列出 PID」，不做 kill / 端口映射 / 命令行全家桶 / 句柄 / 模块（那是 ownx / 后续版本，§6）。
- 输出是**一次快照**：Windows Toolhelp 快照近似一致；Linux `/proc` 枚举非原子（消失的 PID 跳过）。
- 与 proctree 分工：proctree 展示父子树；pidofx 按名查扁平列表。禁止把 `--name` 子树复制进本工具。
- 人类默认轨一行一个 PID（管道友好）。经典 Linux `pidof` 用空格分隔同一行；本工具不模仿该格式。

## 2. 命令面

```
pidofx <name>... [options]
```

入口形态论证（conventions §1.1）：pidofx 只有一个核心动作——「按名列出匹配进程」。参数是名词（进程名），选项是修饰（`--json`、`-v`）。做成 `pidofx list` 子命令会把尚未批准的 kill 升格进命令面。故采用**平坦式**。

对标：Linux `pidof`、`pgrep -l`、PowerShell `Get-Process -Name`。xutils 侧做成双轨输出；第一版不做端口、路径、命令行、父进程。

JSON envelope 的 `command` 字段恒为工具名 `pidofx`（对齐 sizex / timex / proctree 平坦式惯例）。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（第一版）** | 平坦式；一个或多个进程名；Windows Toolhelp + Linux `/proc/comm`；双轨；`-v` 附名称 | 最小可用集，本文档定稿范围 |
| v0.2+（扩展，仅记录不实现） | `--port`、`--command-line`、`--paths`、`--parent`、启动时间 / 内存、macOS `libproc` | 见 §10 |

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `QueryResult` |
| `-q, --quiet` | 只输出结果本身：人类轨一行一个 PID。JSON 轨不受 `-q` 影响。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：人类轨每行 `pid<TAB>name`。可叠加 `-vv`：stderr 追加 `match_count=<n> platform=<...>`。stdout 结果轨不受 `-vv` 影响 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅点缀 `-v` 行的 `name`，无色时仍打印 name，信息不丢失 |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `pidofx 0.1.0` |

**不提供 `--dry-run`**：pidofx 是只读工具，无任何修改系统状态的操作，故 `--dry-run` 无意义、不实现。

### 2.2 位置参数：进程名

| 项 | 说明 |
|----|------|
| `<name>...` | 一个或多个进程名。至少一个。多个名为**并集**：任一查询命中即入结果。按 **pid 升序**，同 pid 去重 |

规则：

- 无位置参数 → 退出码 **2**（`usage_error`）。
- 任一名字为空字符串 → 退出码 **3**（`invalid_input`），发生在快照之前。
- 至少一命中 → **0**。
- 零匹配 → **1**（`no_match`，操作已执行结果为否）。
- 不提供 `--name` flag（那是 proctree 的树过滤）；本工具用位置参数。
- 不把 `-` 当作 stdin；`-` 就是要查找的进程名。

名字匹配（写死，与 proctree `--name` 规则对齐，但不组树）：

- **Windows**：对 Toolhelp `szExeFile` **大小写不敏感**。查询可带或不带 `.exe`（`explorer` 匹配 `explorer.exe`；`explorer.exe` 亦匹配）。不匹配完整路径。
- **Linux**：对 `/proc/<pid>/comm` **精确匹配**（内核 comm 最长 15 字节，截断后的名字才是匹配键；文档与 `--help` 注明）。不匹配 `cmdline` 的 argv0。

### 2.3 人类轨

默认一行一个 PID，无名字、无表头。

```
6240
9012
```

`-v` 示例：

```
6240	pidofx.exe
```

规则：

- `-q`：与默认相同，一行一个 PID；并抑制 `-vv` 写到 stderr 的摘要。
- 失败（退出码 2/3/5，以及零匹配的 1）：人类轨不写 stdout；错误写 stderr。`--json` 仍输出 envelope。
- 不把颜色当作唯一信息。

### 2.4 stdin

不适用。v0.1 不从 stdin 读名字列表。见 §6。

### 2.5 示例即契约（`--help` 内嵌，每条都有对应测试）

输出因机器而异，测试断言退出码与 JSON 字段形状，**不断言具体 PID 数值**（自发现除外：断言至少一命中且 pid 为整数）。

示例 1 — 按名自发现：

```bash
pidofx pidofx
# → stdout: 至少一行 PID（含本工具进程；Windows 匹配 pidofx.exe）
# → 退出码 0
```

示例 2 — JSON：

```bash
pidofx --json pidofx
# → stdout: 单个 JSON envelope（§4.1），tool=pidofx，ok=true，result.platform 为 windows 或 linux，processes 至少一项
# → 退出码 0
```

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 pidofx 触发场景，不改写 0–5/124 的含义。

| 退出码 | 含义 | pidofx 触发场景 |
|--------|------|-----------------|
| 0 | 成功 | 至少一命中 |
| 1 | 一般性失败 / 结果为否 | 零匹配（`no_match`） |
| 2 | 用法错误 | 未知 flag、缺少进程名 |
| 3 | 输入无效 | 空名字；macOS 等非目标平台（`unsupported_platform`） |
| 4 | 资源不存在 | v0.1 不按 PID 查询，此码不会出现 |
| 5 | 权限不足 | 快照本身失败（Toolhelp `CreateToolhelp32Snapshot` 失败，或无法读 `/proc`） |
| 10-63 | 工具自定义 | 暂无占用（v0.1 不占用自定义段） |
| 124 | 超时 | 预留（v0.1 无超时控制，此码不会出现） |

v0.1 实际可能出现的退出码：**0、1、2、3、5**（本机 Windows 实跑覆盖 0/1/2/3；5 若无法构造则测试 skip 并注明；macOS 的 3 仅在该平台出现）。

报错策略：

- 用法/输入错误（2/3）发生在快照之前或平台不受支持时，`result=null`。
- 零匹配（1）：`result=null`。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。`command` 恒为 `pidofx`。

成功示例（对应 §2.5 示例 2，processes 已截断）：

```json
{
  "tool": "pidofx",
  "version": "0.1.0",
  "command": "pidofx",
  "ok": true,
  "result": {
    "platform": "windows",
    "queries": ["pidofx"],
    "match_count": 1,
    "processes": [
      { "pid": 6240, "name": "pidofx.exe" }
    ]
  },
  "error": null
}
```

出错示例 — 零匹配（退出码 1）：

```json
{
  "tool": "pidofx",
  "version": "0.1.0",
  "command": "pidofx",
  "ok": false,
  "result": null,
  "error": { "code": "no_match", "message": "没有匹配的进程：no-such-pidofx-name-xyz" }
}
```

用法错误（退出码 2）：`result=null`，`error.code="usage_error"`。

### 4.2 result schema

顶层 `result`（成功时）：

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `queries` | string[] | 否 | 本次查询的进程名，顺序与命令行一致 |
| `match_count` | integer | 否 | `processes` 长度 |
| `processes` | array | 否 | 命中列表，已按 pid 升序、同 pid 去重 |

每个进程字段**始终出现**：

| 字段 | 类型 | 说明 |
|------|------|------|
| `pid` | uint32 | 非 null |
| `name` | string | Windows `szExeFile` / Linux `comm`（去尾部换行） |

机器轨始终带 `name`；人类默认轨只印 PID，来自同一 `processes`。序列化：非 ASCII 进程名原样 UTF-8，不 `\uXXXX` 转义。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `unsupported_platform` · `no_match` · `permission_denied`

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag、缺少进程名 |
| `invalid_input` | 3 | 空进程名 |
| `unsupported_platform` | 3 | 非 Windows/Linux（v0.1 含 macOS） |
| `no_match` | 1 | 零匹配 |
| `permission_denied` | 5 | 无法取得进程快照 |

## 5. 平台与编码规则

### 5.1 Windows

- 枚举：`CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)` + `Process32FirstW` / `Process32NextW`。
- 记录仅 `th32ProcessID` 与 `szExeFile`。v0.1 **不** `OpenProcess`，不查询路径 / 会话 / WOW64。
- 进程名：`szExeFile` 经 UTF-16 → UTF-8。

### 5.2 Linux

- 枚举：读 `/proc` 下纯数字目录。某 PID 在读 `comm` 前消失则跳过。
- `comm`：`/proc/<pid>/comm`，去掉末尾换行。匹配键最长 15 字节（内核截断）。
- 不读 `cmdline`、`stat`、`exe`。
- 快照**非原子**。

### 5.3 macOS 与其它

v0.1 **非运行目标**。可编译；运行返回 `unsupported_platform`、退出码 **3**。不做 `libproc` / `sysctl` kinfo。

Linux 本机未实跑时，交叉编译成功 ≠ 运行验证通过，发版报告必须注明。

### 5.4 编码

所有文本按 UTF-8 处理（conventions §4）。Windows 入口将宽命令行转为 UTF-8（与 hashx/headx/encx/proctree 相同）。

## 6. 非目标

- ❌ 不杀进程、不改优先级、不发送信号（不是 `kill` / `taskkill`）。
- ❌ 不做 `--port`、`--command-line`、`--paths`、`--parent`、启动时间、内存表（后续扩展，§10）。
- ❌ 不做进程树、`--depth`、`--pid` 子树（那是 proctree 的领域）。
- ❌ 不做从 stdin 读名字列表。
- ❌ 不做 macOS 真实现（v0.1）。
- ❌ 不抽取 `xutils-cpp/libs/`（不改 hashx/headx/encx/proctree/watchfile 源码与行为）。
- ❌ 不改 `samples/generate.ps1`、`docs/conventions.md`。
- ❌ 不做 man / shell 补全；不做 AI 增强层。

## 7. 架构

分层对齐 hashx/headx/encx/proctree（conventions §14 的 C++ 翻译）。**不**提取 `libs/`，**不**链接 `proctree_core`。名字匹配规则允许复制约 20 行。

```
xutils-cpp/
├─ CMakeLists.txt              # 交叉点：追加 apps/pidofx 与 tests/pidofx
├─ vcpkg.json                  # 仅改 description，不追加依赖
├─ apps/pidofx/
│  ├─ CMakeLists.txt
│  └─ src/
│     ├─ main.cpp
│     ├─ cli/                  # CLI11 平坦选项、帮助示例
│     ├─ core/                 # snapshot_* 为 I/O；match.cpp 为纯函数
│     └─ output/               # 双轨；nlohmann-json 只出现在本层
└─ tests/pidofx/
```

### 7.1 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | 平坦 flag、位置参数进程名 | vcpkg `cli11` 已有 2.x | 手工 getopt | conventions §5；不新增 CLI 库 | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 已有 3.x | 手写拼接 | 与 hashx/headx/encx/proctree 同源；仅 output 层 | N/A |
| doctest | 单测与命令级驱动 | vcpkg `doctest` 已有 2.x | Catch2 | 与 hashx 一致。**仅测试，不入发布物** | N/A |
| Win32 Toolhelp | Windows 枚举 | 系统自带 | WTSEnumerateProcesses；NtQuerySystemInformation | 选用 Toolhelp；无需额外依赖 | N/A |
| `/proc` | Linux 枚举 | 内核接口 | libprocps | 选用 `/proc`；无第三方 | N/A |
| C++20 标准库 | 容器 / 可选类型 | 实现自带 | — | 匹配纯函数不引入图库 | N/A |

根 `CMakeLists.txt` 不把新 `find_package` 做成全局依赖。OpenSSL 仍只给 hashx，libiconv 仍只给 encx。本机 `VCPKG_ROOT` 用 scoop vcpkg，与已跑通的 hashx/proctree 同一套，不要第二份 vcpkg。Windows 可执行文件链 `shell32`（UTF-8 命令行，同 encx/proctree）。

## 8. 测试计划

对齐 conventions §6 三层。匹配是纯函数；快照与命令级测试必须走真实 I/O，**禁止**把 Toolhelp / `/proc` 当纯函数 mock 掉命令级用例。

### 8.1 核心单元测试（`match.cpp`，注入 `vector<ProcessRecord>`）

- Windows：忽略大小写、可省略 `.exe`；前缀不匹配（`note` 不匹配 `notepad.exe`）。
- Linux：精确 comm；大小写敏感；`.exe` 后缀不匹配。
- 多查询并集；同 pid 去重；结果按 pid 升序。

### 8.2 命令级（拉起真实 `pidofx`）

- §2.5 两条 `--help` 示例各一条测试（退出码 0；JSON `tool`/`ok`/`platform`/`processes`）。
- `--help` 文本含这两条示例字符串，以及 Linux `comm` 15 字节 / `TASK_COMM_LEN` 说明。
- `-V` → `pidofx 0.1.0`。
- 未知 flag → 2；无进程名 → 2。
- 空名字 → 3。
- `no-such-pidofx-name-xyz` → 1。
- 5（快照失败）无法构造则 skip 并注明。

### 8.3 smoke

`scripts/smoke.ps1`：`ValidateSet` 含 `pidofx`；`-V`、自名命中退出 0、`--json` envelope、零匹配退出 1。CI `release-cpp.yml` 追加 `pidofx-v*`。

## 9. 发布

### 9.1 单文件二进制

- 产物：`pidofx.exe` / `pidofx`。win-x64 优先。C++ 不交叉编译作为发布手段。
- `-V/--version` 输出 `pidofx 0.1.0`。独立附注标签 `pidofx-v0.1.0`。
- 语言标准：C++20。

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `pidofx.exe` |
| `linux-x64` / `osx-arm64` | `pidofx` |

### 9.2 交叉点登记

| 路径 | 本版改动 |
|------|----------|
| `xutils-cpp/CMakeLists.txt` | `add_subdirectory(apps/pidofx)` + `tests/pidofx` |
| `xutils-cpp/vcpkg.json` | description 含 pidofx；**不追加依赖** |
| `.github/workflows/release-cpp.yml` | tags 增加 `pidofx-v*` |
| `scripts/smoke.ps1` | `ValidateSet` 加 `pidofx` 与冒烟用例 |
| `README.md` | 目录表一行 + 注脚 C++ 线已含 pidofx |
| `samples/generate.ps1` | 不改 |
| `docs/conventions.md` | 不改 |
| `xutils-dotnet/**`、`xutils-go/**`、既有 C++ 工具源码 | 不碰 |

## 10. 未来演进（先记录，不实现）

| 演进项 | 说明 | 归属 |
|--------|------|------|
| `--port` | 按监听端口反查 PID | v0.2+ |
| `--command-line` | 匹配 / 展示 cmdline | v0.2+ |
| `--paths` | 可执行路径 | 按需 |
| `--parent` | 附带 ppid | 按需 |
| 启动时间 / 内存 | 第一版表头 | 按需 |
| macOS `libproc` | 真运行支持 | 按需 |
| man / completion | 对齐 pathx | 按需 |
