# portcheck — 一次性 TCP/UDP 可连接性检查

> 状态：v0.3.1 补丁定稿 · 技术栈：Go · 版本目标：0.3.1 · 日期：2026-09-26
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 分期依据：v0.2 已发布（TCP + `--ipv4` / `--ipv6`）。v0.3 只做 **`--udp`**：对 `host:port` 发一次空 UDP 数据报。缺省仍是 TCP，与 v0.2 兼容。禁止做占用查询（ownx）、`--watch`、端口范围、banner。不是扫描器。不改 dnsx。
> portcheck 是 Go 项目（`xutils-go/`）的第四个工具，与 waitx / retryx / sizex 同线。落地路径：`cmd/portcheck` + `internal/portcheck/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。`docs/conventions.md` §5 示例目录已写 `cmd/portcheck`，与本裁决一致。`release-go.yml` 的 `portcheck-v*` 已覆盖。

## 1. 一句话定位

portcheck 对用户**明确指定**的主机与端口做**一次性**可连接性检查：缺省 TCP（三次握手成功即立刻关闭，不发送应用数据）；加 `--udp` 则发一次空 UDP 数据报并等待应答。**不是端口扫描器**，默认不修改系统状态。v0.2 起可用 `--ipv4` / `--ipv6` 强制地址族；v0.3 起 `--udp` 可与这两 flag 组合。

核心边界（防止功能膨胀）：

- 只做「立刻探一次并给出退出码」，不做等到条件成立（那是 waitx 的领域，§6）。
- 不做「谁占用了端口」、不做 `--watch` 常驻、不做端口范围/网段扫描、不做 banner。
- 主机与端口必须由用户给出；不猜测默认端口，不从进程表反查。`--udp` 是布尔 flag，不是位置参数，也不引入 `--tcp`。
- 网络是 I/O，不是纯函数；测试用本机监听 / 关闭端口 / 自建 UDP 应答桩 / 可注入拨号，禁止拿真实公网当门禁。

### 1.1 与 waitx 的分界

| | portcheck | waitx |
|--|-----------|-------|
| 动作 | 立刻探一次 | 等到条件成立（可 `--once`） |
| 目标 | TCP（缺省）或 `--udp` 的 `host`+`port` | `file` / `tcp` / `http` |
| 不通 | 退出码 **1** | `--once` 为 1；等待超时为 **124** |
| 超时 | 单次探测超时仍视为不通（**1**），不占用 124 | 总等待墙钟耗尽为 **124** |

脚本里「现在通不通」用 portcheck；「等到通了再继续」用 `waitx tcp host:port`。

### 1.2 对标与取舍

| 工具 | 核心能力 | portcheck 采纳 | portcheck 不采纳 |
|------|----------|----------------|------------------|
| `nc -z host port` | 一次 TCP/UDP 探测，退出码表示通断 | TCP/UDP 一次探测、退出码表达结果；`-4`/`-6` 式强制族（本工具用长 flag `--ipv4`/`--ipv6`）；UDP 用长 flag `--udp` | 不默认 UDP；不做监听模式；不实现短 flag `-4`/`-6`/`-u` |
| `wait-for-it` | 等 `host:port` 可连 | `host:port` 语法 | 不轮询等待（waitx） |
| nmap / masscan | 扫描、服务识别 | 无 | 扫描器；明确非目标。UDP 超时（nmap 的 open\|filtered）**不算成功** |
| `ss` / `netstat` | 谁占用了端口 | 无 | 占用查询是 ownx 的领域 |

入口形态（conventions §1.1）：只有一个核心动作——「检查该主机该端口现在能否探测通」，故 **平坦式**（无子命令）。`host` / `port` 是名词参数；`--ipv4` / `--ipv6` / `--udp` 是修饰。

## 2. 命令面

```
portcheck [选项] <host:port>
portcheck [选项] <host> <port>
```

`command` 字段恒等于工具名 `portcheck`（对齐 sizex / retryx / waitx / timex 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| 单参数 | `host:port` 或 `[ipv6]:port`；端口 1–65535 的十进制整数；主机非空 |
| 双参数 | `<host> <port>`：主机非空（IPv6 裸地址无需方括号），端口同上 |
| 缺省 / 多余 | 用法错误（退出码 **2**） |

两种写法语义相同，规范化目标为 `net.JoinHostPort(host, port)`（IPv6 带方括号）。`--udp` 不是第三种位置写法，也不接受 `udp:host:port` 方案前缀。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 一次性 TCP 探测；`host:port` 或 `host port`；`--timeout`；JSON 机器轨 | 最小可用集；已实现、合入 master 并以 `portcheck-v0.1.0` 打标签发布 |
| v0.2（已发布） | `--ipv4` / `--ipv6`：强制地址族再拨号；两者同现 → 退出码 2 | 已实现、合入 master 并以 `portcheck-v0.2.0` 打标签发布 |
| v0.3（已发布） | `--udp`：发一次空 UDP 数据报；可与 `--ipv4` / `--ipv6` 组合；缺省仍 TCP | 已实现、合入 master 并以 `portcheck-v0.3.0` 打标签发布；不传 `--udp` 时与 v0.2 拨号行为兼容（当时 envelope `version` 为 `0.3.0`，不新增 result 字段） |
| **v0.3.1（本版）** | 无新 flag、无新 result 字段。取消时关闭 UDP 连接并按信号区分退出码；与取消交错的明确 UDP 拒绝仍为退出码 1 | 补丁；envelope `version` 为 `0.3.1`；不覆盖 `portcheck-v0.3.0` |
| v0.4+（扩展，仅记录不实现） | `--watch`、占用查询、端口范围、banner | 见 §6 |

v0.3 兼容说明：不传 `--udp` 时仍走 TCP（缺省 DualStack `tcp`；`--ipv4`/`--ipv6` 同 v0.2）。人类轨与 JSON `result` 字段集合与 v0.2 相同。后续扩展**不得**把本工具做成扫描器或占用查询器。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `CheckReport` |
| `-q, --quiet` | 只输出结果本身：stdout 仅 `open` 或 `closed`；抑制 stderr 详细信息；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出拨号摘要（含 `tcp` / `tcp4` / `tcp6` / `udp` / `udp4` / `udp6`）；`-vv` 追加错误原文 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `--ipv4` | 仅 IPv4 拨号（§2.2.1） |
| `--ipv6` | 仅 IPv6 拨号（§2.2.1） |
| `--udp` | 一次性 UDP 探测（§2.2.2）。无短 flag（不实现 `-u`）。不提供 `--tcp`：TCP 是缺省 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `portcheck 0.3.1` |

**不提供 `--dry-run`**：portcheck 默认不修改系统状态，探测是只读 connect / 一次 UDP 数据报；`--dry-run` 无意义、不实现。

### 2.2 工具选项

| 选项 | 短 | 类型 | 默认 | 说明 |
|------|-----|------|------|------|
| `--timeout <duration>` | `-t` | duration | `3s` | 单次探测墙钟（TCP 拨号，或 UDP 的 dial+write+read）。必须 `> 0`；`0` 或负值 → 退出码 **2**。非法格式 → 退出码 **3** |
| `--ipv4` | 无 | bool | false | 强制 IPv4。无短 flag（不实现 `-4`） |
| `--ipv6` | 无 | bool | false | 强制 IPv6。无短 flag（不实现 `-6`） |
| `--udp` | 无 | bool | false | 发一次空 UDP 数据报并等待应答。无短 flag（不实现 `-u`） |

Duration 格式与 waitx / retryx 相同：Go `time.ParseDuration`（`500ms`、`2s`、`1m30s`）。

探测超时视为**不通**（退出码 **1**），不是 GNU timeout 式的「等待耗尽」（不占用 **124**）。`--timeout 0` 禁止，避免对黑洞地址无限等待。

### 2.2.1 `--ipv4` / `--ipv6`（v0.2）

强制地址族后再探测：把 `net.Dialer` 的 network 从缺省 `tcp`/`udp` 换成带族后缀的名字。

- **缺省**（两 flag 均未出现）：`tcp` 或（`--udp` 时）`udp`，Go DualStack；系统解析器决定 IPv4/IPv6。不传 `--udp` 时与 v0.2 兼容。
- `--ipv4`：只走 IPv4（`tcp4` / `udp4`）。
- `--ipv6`：只走 IPv6（`tcp6` / `udp6`）。
- **两者同现**（`--ipv4 --ipv6`，顺序无关，与是否 `--udp` 无关）：`error.code="usage_error"`，退出码 **2**，**不发起探测**。`--help` / `-V` 仍优先于互斥检测。
- 字面量与族不匹配（如 `--ipv4 [::1]:1`、`--ipv6 127.0.0.1:1`）仍发起探测；失败视为不通（退出码 **1**），不是输入无效（**3**）。
- `--ipv4` / `--ipv6` 是布尔 flag；不接受取值。

### 2.2.2 `--udp`（v0.3）

对规范化目标发**一次** UDP 数据报，再读一次应答。只发一次，不重试，不解析应答内容（不是 banner）。

- **载荷（契约写死）**：长度为 **0** 的空数据报（无应用数据）。Windows 本机已核实 `Write([]byte{})` 与 0 长度应答均可。不得改发应用协议探测包。
- **通**：收到任意 UDP 应答（含 0 长度）→ `reachable=true`，`last_message=replied`，退出码 **0**（人类轨 `open`）。
- **明确拒绝**：ICMP 不可达 / 端口拒绝（Unix 常见 `connection refused`；Windows 常见 reset / forcibly closed）→ `reachable=false`，退出码 **1**（人类轨 `closed`）。
- **超时**：读截止到期且无应答 → `reachable=false`，**`last_message=timeout`**，退出码 **1**。nmap 式 `open|filtered` 一律为「否」，**不得把超时当成功**。
- **取消**：探测尚未结束时 context 被取消（SIGINT/SIGTERM）必须立刻关闭套接字并返回，不得继续阻塞到原先的读截止。取消不是单次探测超时：退出码按信号为 **130 / 143**，不是 1，也不是 124。本端 Close / `SetDeadline` 造成的错误才按取消或超时归因；Read/Write 已经返回的明确拒绝（如 `connection refused`）仍是退出码 **1**，不得改写成 `interrupted` 或 `timeout`。
- 可与 `--ipv4` / `--ipv6` 组合：`udp` / `udp4` / `udp6`。
- `--udp` 是布尔 flag；不接受取值。不提供 `--tcp`。`--udp` 与 TCP **不是**两个位置参数。

### 2.3 探测规则

TCP（缺省，不传 `--udp`）：

- 满足（通）：TCP 三次握手成功，随后立刻关闭连接；**不发送应用数据**；`last_message=connected`。
- 不通：连接被拒绝、拨号超时、DNS 失败、无路由、网络不可达、强制族下无合适地址等。一律退出码 **1**。

UDP（`--udp`）：见 §2.2.2。DNS 失败、无路由、强制族下无合适地址等同样退出码 **1**，不是 4（主机解析失败是「这次探不通」，不是「参数所指资源缺失」）。

共同：

- 非法 `host:port` 语法、空主机、端口非整数或越界：输入无效（退出码 **3**），**不发起**探测。
- 不支持 `udp:` 方案前缀、Unix socket、裸主机名无端口、端口范围（`80-90`）、CIDR。
- 网络名：缺省 DualStack `tcp`；`--udp` → `udp`；叠加 `--ipv4`/`--ipv6` 见 §2.2.1。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。契约是命令行、输出结构与退出码。端口 **1**（TCPMUX）在本机通常未监听，用作稳定的「不通」夹具；TCP「通」路径由测试起本机 `net.Listen` 覆盖，UDP「通」路径由自建应答桩覆盖，不把公网当门禁。

示例 1 — 一次检查关闭端口（`host:port`）：

```bash
portcheck 127.0.0.1:1
# → stdout: 127.0.0.1:1  closed  <elapsed>  <reason>
# → 退出码: 1
```

示例 2 — 主机与端口分开写：

```bash
portcheck 127.0.0.1 1
# → stdout: 127.0.0.1:1  closed  <elapsed>  <reason>
# → 退出码: 1
```

示例 3 — JSON 机器轨：

```bash
portcheck --json 127.0.0.1:1
# → stdout: 单个 JSON envelope，ok=false，result.reachable=false
# → 退出码: 1
```

示例 4 — 缩短拨号超时：

```bash
portcheck --timeout 500ms 127.0.0.1:1
# → 退出码: 1（不通；超时预算只约束探测，不改退出码语义）
```

示例 5 — 强制 IPv4：

```bash
portcheck --ipv4 127.0.0.1:1
# → stdout: 127.0.0.1:1  closed  <elapsed>  <reason>
# → 退出码: 1
```

示例 6 — 强制 IPv6：

```bash
portcheck --ipv6 [::1]:1
# → stdout: [::1]:1  closed  <elapsed>  <reason>
# → 退出码: 1（本机无 IPv6 仍为不通=1；不把公网当门禁）
```

示例 7 — 一次性 UDP 探测（关闭/无应答端口）：

```bash
portcheck --udp 127.0.0.1:1
# → stdout: 127.0.0.1:1  closed  <elapsed>  <reason>
# → 退出码: 1（ICMP 拒绝或 timeout 都是不通；不得把超时当成功）
```

`--ipv4` 与 `--ipv6` 同现、本机 TCP/UDP 监听成功路径、`--udp --ipv4`、字面量与族不匹配等用例用测试覆盖，不全部写入 `--help`。

### 2.5 stdin 批处理

v0.3 **不支持** `-` 从 stdin 读入多条目标。见 §6。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | TCP 可连接，或 UDP 收到应答 |
| 1 | 一般性失败 / 结果为否 | 本次探测不通（TCP 拒绝/超时；UDP ICMP 不可达/明确拒绝；UDP 超时 `last_message=timeout`；DNS 失败、无路由、强制族下无合适地址等） |
| 2 | 用法错误 | 未知 flag、缺参数、多余参数、`--timeout` ≤ 0、`--ipv4` 与 `--ipv6` 同现 |
| 3 | 输入无效 | duration 无法解析、host:port 语法/端口非法、空主机 |
| 4 | 资源不存在 | v0.3 **不占用**：DNS 失败视为不通（1） |
| 5 | 权限不足 | v0.3 **不占用**（connect / 一次 UDP 无独立权限码） |
| 10–63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | v0.3 **预留不占用**：单次探测超时走 1，与 waitx 等待超时区分 |

信号处理：收到 SIGINT/SIGTERM 时停止探测并立刻关闭连接，退出 130 / 143（shell 惯例）。必须保留具体信号，不得把 SIGTERM 记成 SIGINT。`--help` / `-V` 优先于 `--ipv4`/`--ipv6` 互斥检测。

v0.3 实际可能出现的退出码：**0、1、2、3、130、143**。退出码 4、5、124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"portcheck"`。本版 **不** 在 `result` 中新增 `family` / `network` / `protocol` 字段。

不通（`portcheck --json 127.0.0.1:1`）：

```json
{
  "tool": "portcheck",
  "version": "0.3.1",
  "command": "portcheck",
  "ok": false,
  "result": {
    "host": "127.0.0.1",
    "port": 1,
    "target": "127.0.0.1:1",
    "reachable": false,
    "elapsed_ms": 15.4,
    "timeout_ms": 3000,
    "last_message": "connection refused"
  },
  "error": {
    "code": "unreachable",
    "message": "127.0.0.1:1 closed (connection refused)"
  }
}
```

通（本机 TCP 监听，`ok=true`，`error` 为 `null`）：

```json
{
  "tool": "portcheck",
  "version": "0.3.1",
  "command": "portcheck",
  "ok": true,
  "result": {
    "host": "127.0.0.1",
    "port": 54321,
    "target": "127.0.0.1:54321",
    "reachable": true,
    "elapsed_ms": 1.2,
    "timeout_ms": 3000,
    "last_message": "connected"
  },
  "error": null
}
```

UDP 通（自建应答桩）：`last_message` 为 `"replied"`，其余字段形状相同。UDP 超时：`reachable=false`，`last_message` 为 `"timeout"`，退出码 1。

用法 / 输入错误：`result` 为 `null`，`error.code` 为 `usage_error` / `invalid_input`。

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `CheckReport`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `host` | string | 非空 | 解析后的主机（IPv6 不含方括号） |
| `port` | integer | 非空 | 1–65535 |
| `target` | string | 非空 | 规范化 `host:port`（IPv6 为 `[addr]:port`） |
| `reachable` | bool | 非空 | 是否探测通（TCP 可连或 UDP 收到应答） |
| `elapsed_ms` | float | 非空 | 本次探测墙钟（毫秒） |
| `timeout_ms` | float | 非空 | 配置的探测超时 |
| `last_message` | string | 非空 | 简短说明（`connected` / `replied` / `connection refused` / `timeout` 等） |

本版不新增 `family` / `network` / `protocol` 字段。传输层与强制族只影响探测，不改变 result 形状。

### 4.3 错误码（error.code）

`unreachable` · `usage_error` · `invalid_input`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `unreachable` | 1 | 本次探测不通（含 UDP 超时） |
| `usage_error` | 2 | flag / 参数个数 / `--timeout` ≤ 0 / `--ipv4` 与 `--ipv6` 同现 |
| `invalid_input` | 3 | duration / host:port / 端口无法解析 |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 一行：`<target>  open\|closed  <elapsed>  [<last_message>]`；`-q` 时仅 `open` 或 `closed` | `-v`/`-vv` 拨号摘要；用法/输入错误 |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |

不通时人类轨仍在 **stdout** 写结果行（检查类工具的结果就是通/不通），退出码 1。颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 主机名 / IPv4 / IPv6 字面量按操作系统解析器；Windows 与 Unix 均走 Go `net.Dialer`。
- 换行：本工具不读文件内容；命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：IPv4 `127.0.0.1:port`、IPv6 `[::1]:port`（若本机可监听）、`host port` 两参数形式、`--ipv4` 本机回环、`--udp` 本机应答桩。某平台 Listen 失败则跳过该条并注明，不得用公网替代。
- 时钟与网络均为 I/O：单测可注入拨号函数；命令级测试用本机监听端口、关闭端口与 UDP 应答桩。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做端口扫描、端口范围、网段/CIDR、默认端口表、服务指纹 / banner。
- ❌ 不做 Unix socket、SCTP。本版交付一次性 `--udp`，但不做 UDP 扫描或多包探测。
- ❌ 不做 `--watch` / 轮询常驻（那是 waitx 的等待模型 + 将来 watch 类工具）。
- ❌ 不做「谁占用了端口」（`ss` / `netstat` / PID 反查；那是 ownx）。
- ❌ 不做 HTTP/TLS 探活（那是 waitx `http`）。
- ❌ 不做等到端口可连（那是 `waitx tcp`）。
- ❌ 不做 stdin 批处理、配置文件、man 页、shell 补全（v0.3 仅 `--help`）。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。
- ❌ 不把公网主机或真实互联网当测试门禁。
- ❌ 不实现短 flag `-4` / `-6` / `-u`，不提供 `--tcp`。
- ❌ 不改 dnsx。

本版**交付** `--udp` 一次性探测；不再把它列为非目标。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx / waitx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `net` | TCP dial / UDP 一次数据报 | 标准库 | — | `Dialer` + 超时；`tcp` / `tcp4` / `tcp6` / `udp` / `udp4` / `udp6` | N/A |
| `time` | duration 解析、墙钟 | 标准库 | — | 与 waitx 同一 duration 方言 | N/A |
| `context` | 单次探测取消 | 标准库 | — | `WithTimeout` | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 waitx | N/A |

不引入 Cobra、扫描库、pcap。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.3 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 改 | `--version` 升到 `0.3.0`；追加本机 UDP 应答桩 `--udp`。|
| `.github/workflows/release-go.yml` | 不改 | `portcheck-v*` 已覆盖 |
| `README.md` | 改 | 工具状态表 portcheck 行升到 v0.3.0（目录登记，不改已发布工具行为） |
| `docs/conventions.md` | 不改 | §5 已列举 `cmd/portcheck` |
| `xutils-go/internal/*` 共享提取 | 不提取 | 不改 waitx / dnsx / ownx |

v0.3.1 只把 `scripts/smoke.ps1` 里 portcheck 的 `-V` 与 `--json` `version`、以及 `README.md` 的 portcheck 行升到 `0.3.1`。不改 `go.mod`，不新增 smoke 用例。

不改 waitx / retryx / sizex / dnsx / ownx 行为与 golden。

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。复用 `release-go.yml`（改动范围见 §7.2）。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/portcheck.exe ./cmd/portcheck
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/portcheck     ./cmd/portcheck
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/portcheck     ./cmd/portcheck
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `portcheck.exe` |
| `linux-x64` / `osx-arm64` | `portcheck` |

- 版本 `0.3.1`，独立附注标签 `portcheck-v0.3.1`。不覆盖 `portcheck-v0.3.0`。
- `-V/--version` 输出 `portcheck 0.3.1`。
- 项目位置：`xutils-go/cmd/portcheck/` + `xutils-go/internal/portcheck/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 waitx：`cli` 装配 pflag / 颜色 / 调度；`core` 解析目标与探测（可注入 `DialFunc`，`Options.Network` 为 `tcp` / `tcp4` / `tcp6` / `udp` / `udp4` / `udp6`）；`output` 只渲染 `CheckReport`。
- 核心解析纯函数化并单测；真实 `net.Dial` 与本机 `Listen` / UDP 应答桩是 I/O，单独覆盖。
- 命令级：`os/exec` 构建产物 + 进程内 `cli.Run`；人类轨与 `--json` 双覆盖。
- `--help` 七条示例均有对应测试。
- `--ipv4` 与 `--ipv6` 同现：退出码 2，不得探测。
- UDP 超时注入测试断言 `last_message=timeout` 且退出码 1。本机关闭 UDP 端口只断言退出 1（ICMP 与 timeout 都是「否」）。
- context 取消必须打断 UDP Read/Write（关闭连接），不能只依赖最初的 `SetDeadline`。
- CLI 保留收到的具体信号并交给 `ExitCodeForSignal`；禁止固定传 `os.Interrupt`。Unix 上 SIGINT=130、SIGTERM=143 须实跑进程信号；未实跑不得记为已验证。
- 跨平台显式用例：IPv4 环回、两参数形式、关闭端口 1、本机 TCP 监听成功路径、`--ipv4` 本机回环、`--udp` 本机应答桩；IPv6 `::1` 在 Listen 失败时跳过。

v0.3 已交付 §2.0「v0.3」行：`--udp`。v0.3.1 不新增命令面，只收束已写入的取消关闭与交错拒绝，并把版本对齐到 `0.3.1`。`--watch`、占用查询、端口范围、banner 不得以「顺便」名义进入本版。
