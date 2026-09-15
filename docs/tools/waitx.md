# waitx — 等到条件成立

> 状态：v0.1 已发布 · 技术栈：Go · 版本目标：0.1.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线 · 日期：2026-09-15
> waitx 是 Go 项目（`xutils-go/`）的第三个工具，与 retryx / sizex 同线。落地路径：`cmd/waitx` + `internal/waitx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。

## 1. 一句话定位

waitx 阻塞直到给定目标满足就绪条件（文件出现、TCP 可连、HTTP 探活），是脚本里 `until …; do sleep; done` 的现代、干净、可观测替代：**等到条件成立；默认不修改系统状态**（只做只读探测：stat / TCP connect / HTTP GET）。

核心边界（防止功能膨胀）：

- 只做「等待 / 一次检查」，不做通用表达式引擎（无 CEL/Starlark/JSONPath/脚本条件，§6）。
- 不把 retryx 的命令重试、退避、退出码白名单、stderr 匹配合并进来（那是 retryx 的领域，§6）。
- 探测本身是只读的；不创建/删除文件、不发非 GET 请求、不在就绪后自动执行外部命令。
- 时钟、文件系统、网络都是 I/O，不是纯函数；测试必须注入或夹具化，禁止拿真实公网当门禁。

### 1.1 对标与取舍

| 工具 | 核心能力 | waitx 采纳 | waitx 不采纳 |
|------|----------|------------|--------------|
| GNU `timeout` | 给**已在跑的命令**加墙钟，超时杀进程，退出码 124 | 超时退出码 **124** 的语义对齐 | 不包装、不杀外部命令；waitx 等的是条件，不是「限时执行」 |
| `wait-for-it` | 等 `host:port` TCP；可选 `--` 后续命令；默认超时 15s | TCP 探测、`--timeout` / `--interval` 轮询模型 | 不只做 TCP；v0.1 **不**内置「就绪后 exec 命令」（用 `&&` 组合） |
| Wait4X | 子命令 `tcp` / `http` / `file` 等，功能面很宽 | 三种目标类型；HTTP 期望状态码；`--insecure` | 不做成子命令树；不做 Redis/MySQL 等应用协议；不做并行多目标 |
| `inotifywait` / fsnotify | 内核/平台文件事件 | 无（v0.1 统一轮询，三种 kind 同一模型） | 事件驱动监视是 watchfile（C++ 线）的领域；waitx 不替代 inotify |
| `until curl …; do sleep; done` | 任意命令当条件 | 无 | 那是 retryx；waitx 只用内置探测，不执行用户命令 |
| Docker `healthcheck` / K8s probe | 编排器内探活 | HTTP 2xx、TCP connect 的直觉 | 不做编排、不做 YAML、不做存活/就绪双探针 |

入口形态（conventions §1.1）：waitx 只有一个核心动作——「等到目标就绪」，故 **平坦式**（无子命令），命令名即动词。`file` / `tcp` / `http` 是目标类型名词（对什么执行），不是动词，**不是子命令**：没有 `waitx file --help` 分树，全部 flag 一张表。

不采用的平坦替代：

- **URI 唯一入口**（`file:///C:/Temp/ready.txt`）：早期方案提过，Windows 路径不友好，v0.1 不用。
- **互斥 flag**（`--file` / `--tcp` / `--http`）：属于 conventions 要避免的互斥动作型选项。

## 2. 命令面

```
waitx [选项] <kind> <target>
```

`command` 字段恒等于工具名 `waitx`（对齐 sizex / retryx / timex 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| `kind` | 必填；大小写不敏感，规范化为小写后必须是 `file` / `tcp` / `http`；其它值 → 用法错误（退出码 **2**） |
| `target` | 必填；语义随 kind（见 §2.2）；缺省 → 用法错误（退出码 **2**） |

缺少 `--` 分隔符：v0.1 不执行外部命令，不使用 `--`。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（已发布）** | `file` / `tcp` / `http` 三种探测、`--timeout` / `--interval` 轮询、`--once` 一次检查、`--contains`（file/http）、`--expect-status`、`--insecure`、JSON 机器轨 | 最小可用集；已实现、合入 master 并以 `waitx-v0.1.0` 打标签发布 |
| v0.2+（仅记录不实现） | 就绪后 `--` 执行命令、`--invert`、进程/Unix socket/UDP、事件驱动文件监视、自定义 HTTP 头/方法、多目标并行 | 见 §6 |

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `WaitReport` |
| `-q, --quiet` | 只输出结果本身：抑制 stderr 进度；stdout 仍写结果行（JSON 轨不受影响）；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出每次探测摘要；`-vv` 追加拨号地址、HTTP 状态行、文件大小 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `waitx 0.1.0` |

**不提供 `--dry-run`**：waitx 默认不修改系统状态，探测是只读的；`--dry-run` 无意义、不实现。HTTP GET 若被服务端做成写操作，属服务端契约问题，不在 waitx 边界内。

### 2.2 工具选项

| 选项 | 短 | 类型 | 默认 | 说明 |
|------|-----|------|------|------|
| `--timeout <duration>` | `-t` | duration | `30s` | 总等待墙钟。`0` 表示不限时（可被 Ctrl+C 打断）。非法格式 → 退出码 **3**。负值 → 退出码 **2** |
| `--interval <duration>` | `-i` | duration | `1s` | 失败探测之后、下一次探测之前的间隔。必须 `> 0`；`0` 或负值 → 退出码 **2**。非法格式 → 退出码 **3** |
| `--once` | | bool | `false` | 只探测一次，不等待：满足 → 0，不满足 → **1**。与 `--timeout` / `--interval` 的组合见下 |
| `--contains <text>` | | string | （空=不启用） | `file` / `http`：目标内容须含该 **字面量子串**（UTF-8，非正则）。空字符串 → 退出码 **2**。用于 `tcp` → 退出码 **2** |
| `--expect-status <codes>` | | []int | （空=任意 2xx） | 仅 `http`：逗号分隔精确状态码，如 `200` 或 `200,204`。空=200–299。用于非 http → 退出码 **2**。非整数 → 退出码 **3** |
| `--insecure` | `-k` | bool | `false` | 仅 `https`：跳过 TLS 证书校验。用于 `http://` 或非 http kind → 退出码 **2** |

Duration 格式与 retryx 相同：Go `time.ParseDuration`（`500ms`、`2s`、`1m30s`）。

**`--once` 与超时/间隔**：

- `--once`：恰好一次探测；`--interval` 忽略。
- `--once` 且 `--timeout` 为默认或正值：该次探测的拨号/HTTP 超时取 `--timeout`。
- `--once` 且 `--timeout 0`：该次探测超时固定为 `5s`（避免对黑洞地址无限 SYN）。
- 非 `--once`：总墙钟为 `--timeout`（`0`=不限时）；单次拨号/HTTP 超时 = `min(--interval, 剩余总超时)`，避免探测重叠。

**探测节奏**（非 `--once`）：探测 → 若满足则立即成功；若不满足则 sleep `--interval`（从本次探测**结束**起算）再探，直到满足或总超时。超时后不再发起新探测，退出码 **124**。

### 2.3 各 kind 规则

#### `file <path>` — 等到路径存在（可选内容子串）

- 满足条件：路径存在（`os.Stat` 成功，跟随符号链接，文件或目录均可）。
- `--contains`：路径必须是可读取的普通文件（或可打开的符号链接目标）；内容按 UTF-8 解释，含给定子串即满足。目录或非文件 → 本探测视为未满足（继续等），不立即报退出码 3。
- 内容窗口：文件 ≤ 1 MiB 读全部；更大则只读 **尾部 1 MiB**（日志「Application started」场景）。未在窗口内找到不算满足。
- 权限不足（存在但 `--contains` 打开失败为 permission）→ 该探测记 `permission_denied`；`--once` 时退出码 **5**，等待模式继续重试直到超时（权限可能稍后恢复）。
- Windows 路径同时接受 `/` 与 `\`。

#### `tcp <host:port>` — 等到 TCP 可连接

- `target` 必须是 `host:port` 或 `[ipv6]:port`；端口 1–65535 的十进制整数。
- 满足条件：TCP 三次握手成功，随后立刻关闭；**不发送应用数据**。
- 连接被拒绝、超时、DNS 暂时失败、无路由：均视为未满足，继续等（服务可能尚未起来）。`--once` 时上述情况退出码 **1**，不是 4。
- 非法 host/port 语法或端口越界：输入无效（退出码 **3**），**不进入**等待循环。
- 不支持 `udp:`、Unix socket、裸主机名无端口。

#### `http <url>` — 等到 HTTP 探活成功

- `target` 必须是带 scheme 的 URL：`http://` 或 `https://`；缺 scheme 或其它 scheme → 退出码 **3**。
- 方法固定 **GET**；不跟随重定向（3xx 除非出现在 `--expect-status` 否则不算满足）。
- 默认期望状态码 200–299；`--expect-status` 存在时改为精确匹配列表。
- `--contains`：响应体按 UTF-8 解释，窗口规则同 file（≤1 MiB 全文，否则尾部 1 MiB）。
- TLS：默认用系统 CA；`--insecure` 仅对 `https://` 跳过校验。
- 连接失败、TLS 失败、非期望状态码、body 不含子串：未满足。DNS 暂时失败同样未满足（与 tcp 一致）。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。契约是命令行、输出结构与退出码；耗时为示意，测试不锁死精确毫秒。HTTP 的命令级测试用本地 `httptest`，不把公网当门禁。

示例 1 — 一次检查：当前目录已存在：

```bash
waitx --once file .
# → stdout: file  .  ready  <elapsed>
# → 退出码: 0
```

示例 2 — 等待文件出现（默认超时 30s）：

```bash
waitx --timeout 30s file ./ready.txt
# → 文件已存在：立即 0，stdout 一行 ready
# → 一直不出现：stderr 超时说明，退出码 124
```

示例 3 — 一次检查关闭端口（通常未监听）：

```bash
waitx --once tcp 127.0.0.1:1
# → stdout: （无结果行）
# → stderr: waitx: tcp 127.0.0.1:1 not ready (...)
# → 退出码: 1
```

示例 4 — JSON 机器轨：

```bash
waitx --json --once file .
# → stdout: 单个 JSON envelope，ok=true，result.kind="file"，result.satisfied=true
# → 退出码: 0
```

### 2.5 stdin 批处理

v0.1 **不支持** `-` 从 stdin 读入多条目标。见 §6。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 条件已满足（等待成功，或 `--once` 探测满足） |
| 1 | 一般性失败 / 结果为否 | `--once` 且本次探测不满足（文件不存在、TCP 连不上、HTTP 未达期望） |
| 2 | 用法错误 | 未知 flag、缺 `kind`/`target`、非法 kind、负超时、间隔 ≤0、`--contains` 空串或用于 tcp、`--expect-status` / `--insecure` 用于错误 kind |
| 3 | 输入无效 | duration 无法解析、`--expect-status` 非整数、tcp host:port 语法/端口非法、http URL 非法或缺 scheme |
| 4 | 资源不存在 | v0.1 **不占用**：目标不存在是「未就绪」而不是「参数所指资源缺失」；等待走 124，`--once` 走 1 |
| 5 | 权限不足 | `--once` 且 `file --contains` 因权限无法读取；等待模式不因单次权限失败立即退出 |
| 10–63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | 非 `--once` 且在 `--timeout` 内条件从未满足（`--timeout 0` 时本码不因墙钟触发） |

信号处理（不占用自定义段）：收到 SIGINT/SIGTERM 时停止等待，退出 130 / 143（shell 惯例），**不**记为 124。

v0.1 实际可能出现的退出码：**0、1、2、3、5、124、130、143**。退出码 4 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"waitx"`。

成功（`--once file .`）：

```json
{
  "tool": "waitx",
  "version": "0.1.0",
  "command": "waitx",
  "ok": true,
  "result": {
    "kind": "file",
    "target": ".",
    "satisfied": true,
    "once": true,
    "attempts": 1,
    "elapsed_ms": 1.2,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "exists"
  },
  "error": null
}
```

`--once` 不满足（`ok=false`，`result` 仍保留探测快照）：

```json
{
  "tool": "waitx",
  "version": "0.1.0",
  "command": "waitx",
  "ok": false,
  "result": {
    "kind": "tcp",
    "target": "127.0.0.1:1",
    "satisfied": false,
    "once": true,
    "attempts": 1,
    "elapsed_ms": 15.4,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "connection refused"
  },
  "error": {
    "code": "not_ready",
    "message": "tcp 127.0.0.1:1 not ready (connection refused)"
  }
}
```

等待超时（退出码 124）：

```json
{
  "tool": "waitx",
  "version": "0.1.0",
  "command": "waitx",
  "ok": false,
  "result": {
    "kind": "file",
    "target": "./ready.txt",
    "satisfied": false,
    "once": false,
    "attempts": 31,
    "elapsed_ms": 30012.0,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "not found"
  },
  "error": {
    "code": "timeout",
    "message": "timeout after 30s waiting for file ./ready.txt"
  }
}
```

用法 / 输入错误：`result` 为 `null`，`error.code` 为 `usage_error` / `invalid_input`。

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `WaitReport`。`--timeout 0` 时 `timeout_ms` 为 `null`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `kind` | string | 非空 | `"file"` / `"tcp"` / `"http"` |
| `target` | string | 非空 | 用户给定的目标原文 |
| `satisfied` | bool | 非空 | 条件是否已满足 |
| `once` | bool | 非空 | 是否 `--once` |
| `attempts` | integer | 非空 | 实际探测次数 |
| `elapsed_ms` | float | 非空 | 墙钟耗时（毫秒） |
| `timeout_ms` | float | 可空 | 配置的总超时；不限时为 `null` |
| `interval_ms` | float | 非空 | 配置的间隔（`--once` 时仍报告配置值） |
| `last_message` | string | 非空 | 最后一次探测的简短说明（如 `exists` / `connected` / `status 200` / `connection refused`） |

`--expect-status`、`--contains`、`--insecure` 不单独占 result 字段（v0.1）；是否满足已折叠进 `satisfied` + `last_message`。

### 4.3 错误码（error.code）

`not_ready` · `timeout` · `usage_error` · `invalid_input` · `permission_denied`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `not_ready` | 1 | `--once` 且条件不满足 |
| `timeout` | 124 | 等待超过 `--timeout` |
| `usage_error` | 2 | flag / kind / 选项组合非法 |
| `invalid_input` | 3 | duration / URL / host:port / 状态码列表无法解析 |
| `permission_denied` | 5 | `--once` 文件内容探测权限不足 |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨成功 | 一行：`<kind>  <target>  ready  <elapsed>` | 进度（`waitx:` 前缀）；`-q` 抑制进度 |
| 人类轨失败 | 无 | `waitx:` 错误/未就绪/超时 |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |

颜色仅用于人类轨 stderr 进度：探测中黄色、就绪绿色、超时/用法错误红色。不依赖颜色传达唯一信息。

## 5. 平台与编码规则

- 所有文本（`--contains`、文件/HTTP 体、路径参数）按 UTF-8 处理（conventions §4）。不做编码探测。
- Windows 路径同时接受 `/` 与 `\`；JSON / 人类轨的 `target` 回显用户原文，不做分隔符改写。
- 换行：`--contains` 按原始字节/UTF-8 子串匹配，不把 CRLF 规范成 LF；跨平台测试需各有一条 CRLF 与 LF 夹具。
- TCP：使用 Go `net.Dialer`；Windows / Unix 均连 IPv4/IPv6（系统解析器决定 DualStack）。
- HTTP/TLS：标准库 `net/http`；系统证书库因平台而异，`--insecure` 是跨平台逃逸舱。
- 文件存在性跟随符号链接（`os.Stat`）。Windows junction / reparse 按 Go `os.Stat` 行为；不断言 Win32 独有语义。
- 时钟、文件系统、网络均为 I/O：单测用可注入时钟与探测接口；命令级测试用临时目录、本地监听端口、`httptest`。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做通用表达式引擎（CEL / Starlark / regex 条件 / JSONPath / `jq` 断言）。`--contains` 只做字面量子串。
- ❌ 不做对 retryx 的功能合并：不执行用户命令、不做退避策略、不做退出码白/黑名单、不做 stderr 正则重试。等命令成功请用 retryx；等端口/文件/HTTP 请用 waitx。
- ❌ 不做 GNU `timeout`：不包装、不杀外部进程树。
- ❌ 不做 `inotifywait` / fsnotify 事件环（那是 watchfile 的领域）；v0.1 三种 kind 统一轮询。
- ❌ 不做就绪后 `--` 执行后续命令（wait-for-it 风格）；v0.1 用 shell `&&` 组合。
- ❌ 不做 `--invert` / 等待消失、多目标 AND/OR、并行等待。
- ❌ 不做进程名/PID、UDP、Unix socket、Redis/SQL 等应用协议探活。
- ❌ 不做自定义 HTTP 方法、Header、Basic 认证、请求体（GET + 可选 `--insecure` / `--expect-status` / `--contains` 即可）。
- ❌ 不做 stdin 批处理、配置文件、man 页、shell 补全（v0.1 仅 `--help`）。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx 同一解析器；标准库 `flag` 无短长配对与 count；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `net` | TCP dial | 标准库 | — | `Dialer` + 超时覆盖 tcp kind | N/A |
| `net/http` + `crypto/tls` | HTTP(S) GET、可选跳过校验 | 标准库 | 第三方 resty 等 | 探活不需要重型客户端 | N/A |
| `os` / `io` | 文件 stat / 限量读 | 标准库 | — | file kind | N/A |
| `time` | duration 解析、间隔、墙钟 | 标准库 | — | 与 retryx 同一 duration 方言；时钟经接口注入 | N/A |
| `context` | 总超时与单次探测取消 | 标准库 | — | `WithTimeout` / `WithDeadline` | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 sizex | N/A |
| `net/http/httptest` | 命令级 HTTP 夹具 | 标准库 | — | **仅测试，不入发布物** | N/A |

不引入 fsnotify、Cobra、表达式引擎、重试库。

### 7.2 交叉点文件（v0.1 已落地）

retryx 已先合入 master，smoke 的 `Resolve-GoToolPath` 与 `release-go.yml` 的 `./cmd/${TOOL}` 已泛化。本版只追加 waitx，不覆盖 retryx。

| 文件 | v0.1 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 未改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 已改 | `-Tool` ValidateSet 增加 `waitx`；沿用 `Resolve-GoToolPath -Name waitx` |
| `.github/workflows/release-go.yml` | 已改 | 标签白名单增加 `waitx-v*`；构建路径沿用 `./cmd/${TOOL}` |
| `docs/conventions.md` | 未改 | §5 `src/Waitx` 与 Go 线冲突仅在本文档指出 |
| `xutils-go/internal/*` 共享提取 | 未提取 | 与 sizex/retryx 结构相似但内容不同；未出现「相同且会因同一原因一起变化」的代码，不抽 `internal/cliout` |

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。复用 `release-go.yml`（改动范围见 §7.2）。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/waitx.exe ./cmd/waitx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/waitx     ./cmd/waitx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/waitx     ./cmd/waitx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `waitx.exe` |
| `linux-x64` / `osx-arm64` | `waitx` |

- 版本 `0.1.0`，独立附注标签 `waitx-v0.1.0`。
- `-V/--version` 输出 `waitx 0.1.0`。
- 项目位置：`xutils-go/cmd/waitx/` + `xutils-go/internal/waitx/{cli,core,output}`（对齐 retryx 的工具内分层，避开 sizex 已占用的 `internal/{cli,core,output}`）。**不是** conventions §5 示例中的 `src/Waitx`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。跨平台显式用例：路径分隔符、CRLF/LF 的 `--contains`、TCP 本机环回。未在某平台实跑不得声称该平台运行通过。
