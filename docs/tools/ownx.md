# ownx — 查询谁在监听指定 TCP 端口

> 状态：v0.1 已发布 · 技术栈：C++（CMake + vcpkg，C++ 线第七个工具）· 版本目标：0.1.0 · 日期：2026-09-17
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> v0.1 落地 **查询谁在监听用户指定的 TCP 端口**（给出 pid/名）。只读，不杀进程、不释放句柄。Windows 用 `GetExtendedTcpTable`（或等价），Linux 用 `/proc/net/tcp` + inode；禁止假装同一 API。v0.1 不做 file / dll / service、不做 `--port` 扫描段。
> 与 portcheck 分界：portcheck 是连不连得上；ownx 是谁占用该端口。
> 与 pidofx 分界：pidofx 按进程名查 PID；ownx 按监听端口反查进程。

## 1. 一句话定位

ownx 查询**谁在监听**用户指定的 TCP 端口（给出 pid/名）；**只读，不杀进程、不释放句柄、不发起连接**。

核心边界（防止功能膨胀）：

- 只做「读本机 TCP 监听表 + 解析占用进程」，不做 kill / 关闭句柄 / TCP connect / UDP / 端口扫描。
- 网络表与进程表是 **I/O**，不是纯函数。
- 与 portcheck 分工：portcheck 探「现在通不通」；ownx 答「谁在听」。
- 与 pidofx 分工：pidofx 按名列出 PID；ownx 按端口反查监听者。禁止把 `--port` 塞进 pidofx。

## 2. 命令面

```
ownx <port> [options]
```

入口形态论证（conventions §1.1）：ownx v0.1 只有一个核心动作——「查询该 TCP 端口的监听者」。参数是名词（端口号），选项是修饰（`--json`、`-v`）。做成 `ownx port <port>` 会把尚未批准的 file / dll / service 升格进命令面。故本版采用**平坦式 `ownx <port>`**，不实现 `ownx port <port>`，不提供 `--port` flag。

JSON envelope 的 `command` 字段恒为工具名 `ownx`（对齐 sizex / timex / pidofx 平坦式惯例）。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（第一版）** | 平坦式 `ownx <port>`；只查 TCP LISTEN；Windows `GetExtendedTcpTable` + Linux `/proc/net/tcp`+inode；双轨 | 最小可用集，本文档定稿范围 |
| v0.2+（扩展，仅记录不实现） | `ownx port` 子命令别名、file / dll / service / pid / explain / release、UDP、macOS | 见 §10 |

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `QueryResult` |
| `-q, --quiet` | 只输出结果本身：人类轨一行一个 PID。JSON 轨不受 `-q` 影响。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：人类轨每行 `pid<TAB>name<TAB>address`。可叠加 `-vv`：stderr 追加 `listener_count=<n> platform=<...>`。stdout 结果轨不受 `-vv` 影响 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅点缀 `-v` 行的 `name`，无色时仍打印 name，信息不丢失 |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `ownx 0.1.0` |

**不提供 `--dry-run`**：ownx 是只读工具，无任何修改系统状态的操作，故 `--dry-run` 无意义、不实现。

### 2.2 位置参数：端口

| 项 | 说明 |
|----|------|
| `<port>` | 恰好一个十进制整数，范围 **1–65535** |

规则：

- 无位置参数或多余位置参数 → 退出码 **2**（`usage_error`）。
- 非纯十进制数字、含 `+`/`-`、含范围（`80-90`）、值为 `0` 或 `>65535` → 退出码 **3**（`invalid_input`），发生在读表之前。
- 至少一监听者（含已解析到 pid 的行） → **0**。
- 表中无该端口的 LISTEN 行 → **1**（`no_listener`，操作已执行结果为否）。
- 不提供 `--port` flag；不把 `-` 当作 stdin。
- 只统计 **LISTEN**，不含 ESTABLISHED / TIME_WAIT。
- 同一端口号同时查 IPv4 与 IPv6。

### 2.3 人类轨

默认一行一个监听者：`pid<TAB>name`，无表头。

```
1234	sqlservr.exe
```

`-q` 示例（只印 pid）：

```
1234
```

`-v` 示例：

```
1234	sqlservr.exe	0.0.0.0
```

规则：

- 多监听者按 pid 升序，其次 `family`（ipv4 先于 ipv6），再按 `address` 字典序；同 pid+family+address 去重。
- 失败（退出码 2/3/5，以及无人听的 1）：人类轨不写 stdout；错误写 stderr。`--json` 仍输出 envelope。
- 不把颜色当作唯一信息。

### 2.4 stdin

不适用。v0.1 不从 stdin 读端口列表。见 §6。

### 2.5 示例即契约（`--help` 内嵌，每条都有对应测试）

「无人听」示例用端口 **1**（TCPMUX，本机通常未监听）。「找到监听者」路径由测试/smoke 本机 bind 覆盖，不写入 `--help`（端口不固定）。

示例 1 — 查询未监听端口：

```bash
ownx 1
# → stdout: 空
# → stderr: ownx: 没有进程监听 TCP 端口 1
# → 退出码 1
```

示例 2 — JSON：

```bash
ownx --json 1
# → stdout: 单个 JSON envelope（§4.1），tool=ownx，ok=false，error.code=no_listener，result=null
# → 退出码 1
```

若本机确有进程监听端口 1，示例 1/2 的退出码变为 0；命令级测试对「无人听」另选已确认空闲的端口兜底，`--help` 文本仍固定为上述两条命令字符串。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 ownx 触发场景，不改写 0–5/124 的含义。

| 退出码 | 含义 | ownx 触发场景 |
|--------|------|----------------|
| 0 | 成功 | 至少一个已解析到 pid 的监听者 |
| 1 | 一般性失败 / 结果为否 | 该端口无 LISTEN 行（`no_listener`） |
| 2 | 用法错误 | 未知 flag、缺少端口、多余参数 |
| 3 | 输入无效 | 端口非法（非数字、0、越界、范围）；macOS 等非目标平台（`unsupported_platform`） |
| 4 | 资源不存在 | v0.1 不按路径/句柄查询，此码不会出现 |
| 5 | 权限不足 | 无法读取 TCP 表；或表中有 LISTEN 行但全部 inode/pid 无法解析 |
| 10-63 | 工具自定义 | 暂无占用（v0.1 不占用自定义段） |
| 124 | 超时 | 预留（v0.1 无超时控制，此码不会出现） |

v0.1 实际可能出现的退出码：**0、1、2、3、5**（本机 Windows 实跑覆盖 0/1/2/3；5 若无法构造则测试 skip 并注明；macOS 的 3 仅在该平台出现）。

报错策略：

- 用法/输入错误（2/3）发生在读表之前或平台不受支持时，`result=null`。
- 无人听（1）：`result=null`。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。`command` 恒为 `ownx`。

成功示例（本机 bind 后查询，listeners 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.1.0",
  "command": "ownx",
  "ok": true,
  "result": {
    "platform": "windows",
    "port": 54321,
    "listener_count": 1,
    "listeners": [
      { "pid": 6240, "name": "ownx_tests.exe", "address": "127.0.0.1", "family": "ipv4" }
    ]
  },
  "error": null
}
```

出错示例 — 无人听（退出码 1）：

```json
{
  "tool": "ownx",
  "version": "0.1.0",
  "command": "ownx",
  "ok": false,
  "result": null,
  "error": { "code": "no_listener", "message": "没有进程监听 TCP 端口 1" }
}
```

用法错误（退出码 2）：`result=null`，`error.code="usage_error"`。

### 4.2 result schema

顶层 `result`（成功时）：

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `port` | integer | 否 | 本次查询的端口（1–65535） |
| `listener_count` | integer | 否 | `listeners` 长度 |
| `listeners` | array | 否 | 监听者列表，已排序去重 |

每个监听者字段**始终出现**：

| 字段 | 类型 | 说明 |
|------|------|------|
| `pid` | uint32 | 非 null；Linux 若个别 inode 未映射则为 0（仅当至少另有已解析 pid 时出现在成功结果里） |
| `name` | string | Windows Toolhelp `szExeFile` / Linux `comm`（去尾部换行）；解析失败则为空串 |
| `address` | string | 绑定地址：`0.0.0.0`、`127.0.0.1`、`::`、`::1` 等规范形式，不含端口 |
| `family` | string | `ipv4` 或 `ipv6` |

机器轨始终带 `name`/`address`/`family`；人类默认轨只印 pid 与 name，来自同一 `listeners`。序列化：非 ASCII 进程名原样 UTF-8，不 `\uXXXX` 转义。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `unsupported_platform` · `no_listener` · `permission_denied`

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag、缺少端口、多余参数 |
| `invalid_input` | 3 | 端口非法 |
| `unsupported_platform` | 3 | 非 Windows/Linux（v0.1 含 macOS） |
| `no_listener` | 1 | 该端口无 LISTEN 行 |
| `permission_denied` | 5 | 无法读取 TCP 表，或全部监听者无法解析 pid |

## 5. 平台与编码规则

### 5.1 Windows

- 枚举：`GetExtendedTcpTable`，`TCP_TABLE_OWNER_PID_LISTENER`，分别查询 `AF_INET` 与 `AF_INET6`。
- 记录：`dwOwningPid`、本地地址、本地端口。v0.1 **不**关闭套接字，不 `bind`/`connect` 探测。
- 进程名：对表中出现的 PID 做一次 `CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)` 映射（复制 pidofx 约 20 行，**不**链接 `pidofx_core`）。不 `OpenProcess` 取完整路径。
- 地址：IPv4 用点分十进制；IPv6 用规范文本（不含方括号）。

### 5.2 Linux

- 读 `/proc/net/tcp` 与 `/proc/net/tcp6`。state `0A`（TCP_LISTEN）且本地端口匹配才入选。
- 端口字段为十六进制（如 `0016` = 22）。IPv4 地址为八位十六进制（小端主机序按常见 `/proc` 约定解析）。
- inode 通过扫描 `/proc/<pid>/fd` 中指向 `socket:[inode]` 的符号链接反查 pid；名来自 `/proc/<pid>/comm`（去换行）。
- 某 PID 在扫描中消失则跳过该 fd。快照**非原子**。
- 不读 `cmdline`、`exe`，不调用 `ss`/`netstat`。

### 5.3 macOS 与其它

v0.1 **非运行目标**。可编译；运行返回 `unsupported_platform`、退出码 **3**。不做 `libproc` / `sysctl`。

Linux 本机未实跑时，交叉编译成功 ≠ 运行验证通过，发版报告必须注明。

### 5.4 编码

所有文本按 UTF-8 处理（conventions §4）。Windows 入口将宽命令行转为 UTF-8（与 hashx/headx/encx/proctree/pidofx 相同）。

## 6. 非目标

- ❌ 不杀进程、不释放句柄、不关闭套接字、不发送信号。
- ❌ 不做 file / dll / service / pid / explain / ancestry / release（后续扩展，§10）。
- ❌ 不做 UDP、Unix socket、SCTP；不做 ESTABLISHED 连接列表。
- ❌ 不做端口范围 / 网段扫描、不做 `--port` flag。
- ❌ 不做 TCP connect 可连接性检查（那是 portcheck 的领域）。
- ❌ 不做按进程名查 PID（那是 pidofx 的领域）。
- ❌ 不做从 stdin 读端口列表。
- ❌ 不做 macOS 真实现（v0.1）。
- ❌ 不抽取 `xutils-cpp/libs/`（不改 hashx/headx/encx/proctree/watchfile/pidofx 源码与行为）。
- ❌ 不改 `samples/generate.ps1`、`docs/conventions.md`。
- ❌ 不做 man / shell 补全；不做 AI 增强层。

## 7. 架构

分层对齐 hashx/headx/encx/proctree/pidofx（conventions §14 的 C++ 翻译）。**不**提取 `libs/`，**不**链接 `pidofx_core`。

```
xutils-cpp/
├─ CMakeLists.txt              # 交叉点：追加 apps/ownx 与 tests/ownx
├─ vcpkg.json                  # 仅改 description，不追加依赖
├─ apps/ownx/
│  ├─ CMakeLists.txt
│  └─ src/
│     ├─ main.cpp
│     ├─ cli/                  # CLI11 平坦选项、帮助示例
│     ├─ core/                 # parse_port / parse_proc_tcp 为纯函数；snapshot_* 为 I/O
│     └─ output/               # 双轨；nlohmann-json 只出现在本层
└─ tests/ownx/
```

### 7.1 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | 平坦 flag、位置参数端口 | vcpkg `cli11` 已有 2.x | 手工 getopt | conventions §5；不新增 CLI 库 | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 已有 3.x | 手写拼接 | 与 hashx/pidofx 同源；仅 output 层 | N/A |
| doctest | 单测与命令级驱动 | vcpkg `doctest` 已有 2.x | Catch2 | 与 hashx 一致。**仅测试，不入发布物** | N/A |
| iphlpapi `GetExtendedTcpTable` | Windows 监听表 | 系统自带 | `GetTcpTable`（无 PID）；`GetExtendedUdpTable` | 选用 GetExtendedTcpTable；链 `iphlpapi`/`ws2_32` | N/A |
| Win32 Toolhelp | Windows 进程名 | 系统自带 | `QueryFullProcessImageName` | 与 pidofx 同口径；不 OpenProcess | N/A |
| `/proc/net/tcp` + inode | Linux 监听表 | 内核接口 | libnl；`ss` | 选用 `/proc`；无第三方 | N/A |
| C++20 标准库 | 容器 / 可选类型 | 实现自带 | — | 解析纯函数不引入图库 | N/A |

根 `CMakeLists.txt` 不把新 `find_package` 做成全局依赖。OpenSSL 仍只给 hashx，libiconv 仍只给 encx。本机 `VCPKG_ROOT` 用 scoop vcpkg，与已跑通的 hashx/pidofx 同一套，不要第二份 vcpkg。Windows 可执行文件另链 `shell32`（UTF-8 命令行）。

## 8. 测试计划

对齐 conventions §6 三层。端口解析与 `/proc/net/tcp` 行解析是纯函数；TCP 表与命令级测试必须走真实 I/O，**禁止**把 `GetExtendedTcpTable` / `/proc` 当纯函数 mock 掉命令级用例。

### 8.1 核心单元测试（无 I/O）

- `parse_port`：`80`/`65535` 合法；空串、`0`、`65536`、`abc`、`80-90`、`+80`、多余空白非法。
- 伪造 `/proc/net/tcp` 行：hex 端口 `0050` → 80；state `0A` 入选；非 LISTEN 丢弃；不匹配端口丢弃。
- 多监听者按 pid / family / address 排序去重。

### 8.2 命令级（拉起真实 `ownx`）

- §2.5 两条 `--help` 示例各一条测试（`--help` 文本含这两条命令字符串）。
- 端口 1 若无人听：退出码 1；若有人听则改用已确认空闲端口断言 `no_listener`。
- `--json 1`（或空闲端口）：envelope `ok=false`，`error.code=no_listener`。
- `-V` → `ownx 0.1.0`。
- 未知 flag → 2；无端口 → 2；多余参数 → 2。
- `0` / `65536` / `80-90` → 3。
- 本机 bind `127.0.0.1` 临时端口后 `ownx <p>` → 0，且 listeners 含测试进程 pid。
- 5（读表失败）无法构造则 skip 并注明。

### 8.3 smoke

`scripts/smoke.ps1`：`ValidateSet` 含 `ownx`；`-V`、无人听退出 1、`--json` envelope、PowerShell `TcpListener` 命中退出 0。CI `release-cpp.yml` 追加 `ownx-v*`。

## 9. 发布

### 9.1 单文件二进制

- 产物：`ownx.exe` / `ownx`。win-x64 优先。C++ 不交叉编译作为发布手段。
- `-V/--version` 输出 `ownx 0.1.0`。独立附注标签 `ownx-v0.1.0`。
- 语言标准：C++20。

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `ownx.exe` |
| `linux-x64` / `osx-arm64` | `ownx` |

### 9.2 交叉点登记

| 路径 | 本版改动 |
|------|----------|
| `xutils-cpp/CMakeLists.txt` | `add_subdirectory(apps/ownx)` + `tests/ownx` |
| `xutils-cpp/vcpkg.json` | description 含 ownx；**不追加依赖** |
| `.github/workflows/release-cpp.yml` | tags 增加 `ownx-v*` |
| `scripts/smoke.ps1` | `ValidateSet` 加 `ownx` 与冒烟用例 |
| `README.md` | 目录表一行 + 注脚 C++ 线已含 ownx |
| `samples/generate.ps1` | 不改 |
| `docs/conventions.md` | 不改 |
| `xutils-dotnet/**`、`xutils-go/**`、既有 C++ 工具源码 | 不碰 |

## 10. 未来演进（先记录，不实现）

| 演进项 | 说明 | 归属 |
|--------|------|------|
| `ownx port <port>` | 与早期方案档字面一致的资源类型前缀；可兼作 `ownx <port>` 别名 | v0.2+ |
| `ownx file` | 谁占用了文件 | v0.2+ |
| `ownx dll` | 哪些进程加载了指定模块 | v0.2+ |
| `ownx service` | 服务占用 | 按需 |
| `ownx pid` / `explain` / `release` | 反向资源列表 / 删不掉原因 / 释放（须 `--dry-run`） | 按需 |
| UDP / 非 LISTEN 连接 | 完整功能范围 | 按需 |
| macOS `libproc` | 真运行支持 | 按需 |
| man / completion | 对齐 pathx | 按需 |
