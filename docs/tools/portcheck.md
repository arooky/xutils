# portcheck — 一次性 TCP/UDP 可连接性检查

> 状态：v0.5.0 分辨探测结果 · 技术栈：Go · 版本目标：0.5.0

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## v0.5.0 探测结果与脚本迁移

普通文本第二列、`-q` 和 JSON / JSONL 的 `result.status` 描述同一结果。旧脚本若用 `open` 判断全部成功或用 `closed` 判断全部失败，请改读 `result.reachable`。TCP 连通仍为 `open`，UDP 收到应答改为 `reply`。失败细分见 §2.3。保留退出码、`error.code` 和 `last_message` 字段，错误说明随平台和探测结果变化。

<details>
<summary>早期方案和版本沿革</summary>

> 分期依据：v0.3.1 已发布（TCP / `--udp` / `--ipv4` / `--ipv6`）。v0.4 只做 **stdin 批处理**：唯一位置参数 `-` 时逐行读取用户显式写出的 `host:port`，串行探测。不传 `-` 时输出字节与 v0.3.1 相同（只升版本号）。禁止做端口范围、CIDR、默认端口表、banner、`--watch`、占用查询（ownx）、并发。不是扫描器。不改 dnsx / waitx。
> v0.4.1 是兼容补丁：只收束 stdout / stderr 写失败的处理（§2.6），并补两条有成功结果的帮助示例；不新增 flag、result 字段或命令面。

## v0.4.3 输入预检和管道中断

三种入口共用目标校验。畸形主机、IPv6 写法或端口在拨号前返回 `invalid_input`。批量预检限制单行、累计原始字节和非空行数，读取慢管道时也响应中断。原有串行探测、重复项、超时和失败聚合规则保持不变。

## v0.4.2 日常使用

根帮助首例为 `portcheck 127.0.0.1:8080`。先确认自己的 TCP 服务已在本机监听，把 8080 换成实际端口。连接成功仅说明该端口此刻可达。未知选项、缺值和无效选项值在标准错误中用中文说明。保留原有机器错误消息、默认结果、退出码和参数语义。

</details>

## 1. 一句话定位

portcheck 对用户**明确指定**的主机与端口做**一次性**可连接性检查：缺省 TCP（三次握手成功即立刻关闭，不发送应用数据）；加 `--udp` 则发一次空 UDP 数据报并等待应答。**不是端口扫描器**，默认不修改系统状态。v0.2 起可用 `--ipv4` / `--ipv6` 强制地址族；v0.3 起 `--udp` 可与这两 flag 组合；v0.4 起唯一位置参数 `-` 时从 stdin 读一组显式目标逐个串行探测（§2.5）。

核心边界（防止功能膨胀）：

- 只做「立刻探一次并给出退出码」，不做等到条件成立（那是 waitx 的领域，§6）。
- 不做「谁占用了端口」、不做 `--watch` 常驻、不做端口范围/网段扫描、不做 banner。
- 主机与端口必须由用户给出；不猜测默认端口，不从进程表反查。`--udp` 是布尔 flag，不是位置参数，也不引入 `--tcp`。
- stdin 批处理只是「把用户写好的多条目标逐条探一次」：每行一个完整 `host:port`，不展开范围、网段或通配，不并发。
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

按 CLI 规范 §10.1 对照 Go 1.27.5 标准库源码。排查本机服务时，`portcheck 127.0.0.1:8080` 默认输出目标、状态和耗时，失败追加简短说明。[DialContext](https://github.com/golang/go/blob/go1.27.5/src/net/dial.go#L511) 对 TCP 可以确认连接已建立，对 UDP 仅建立本地套接字关联。故 UDP 需另做一次写和一次读。按 [OpError 与 DNSError](https://github.com/golang/go/blob/go1.27.5/src/net/net.go#L539) 解包后分类，保留解析阶段和超时信息。只观察这一次操作，不推断端口是否一直关闭。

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
portcheck [选项] -
```

`command` 字段恒等于工具名 `portcheck`（对齐 sizex / retryx / waitx / timex 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| 单参数 | `host:port` 或 `[ipv6]:port`；端口 1–65535 的十进制整数；主机非空 |
| 双参数 | `<host> <port>`：主机非空（IPv6 用裸地址，不加方括号），端口同上 |
| 单参数 `-`（v0.4） | 按字节恰好是 `-`：从 stdin 逐行读取目标并串行探测（§2.5） |
| 缺省 / 多余 | 用法错误（退出码 **2**）。位置参数多于一个且其中任一按字节恰好是 `-`（如 `- 80`、`127.0.0.1 -`）同样是 **2**，不读 stdin |

两种写法语义相同，规范化目标为 `net.JoinHostPort(host, port)`（IPv6 带方括号）。`--udp` 不是第三种位置写法，也不接受 `udp:host:port` 方案前缀。

[net.SplitHostPort](https://pkg.go.dev/net#SplitHostPort) 分隔主机和端口，能拆开 `[127.0.0.1]:80` 也不代表该形式是合法 IPv6。单参数或清单只允许 IPv6 使用方括号，如 `[fe80::1%eth0]:80`；分开写对应 `fe80::1%eth0 80`。每个参数可在两端有空白，合写目标内部的空白非法。

- IPv6 和纯数字点分 IPv4 按 [netip.ParseAddr](https://pkg.go.dev/net/netip#ParseAddr) 校验。IPv6 可带一个非空的作用域名或编号。IPv4 超过 255、缺段或带多余前导零均拒绝。
- 主机名接受以点分隔的非空标签及可选的末尾根点。标签允许字母、数字、组合标记、下划线和非首尾的连字符。通配、注释、路径、网段、协议前缀和内嵌空白均非法。这里不校验 DNS 名称长度、名称是否存在或接口是否存在。
- 端口只接受 ASCII 十进制数字 1–65535，允许前导零。不接受正负号、协议后缀或范围。参数开头的 `-` 首先按选项解析，位置参数有歧义时可使用 `--`。
- 合法地址和强制地址族不匹配仍按探测失败返回 1。`--ipv4` 和 `--ipv6` 同时出现属于用法错误，返回 2。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 一次性 TCP 探测；`host:port` 或 `host port`；`--timeout`；JSON 机器轨 | 最小可用集；已实现、合入 master 并以 `portcheck-v0.1.0` 打标签发布 |
| v0.2（已发布） | `--ipv4` / `--ipv6`：强制地址族再拨号；两者同现 → 退出码 2 | 已实现、合入 master 并以 `portcheck-v0.2.0` 打标签发布 |
| v0.3（已发布） | `--udp`：发一次空 UDP 数据报；可与 `--ipv4` / `--ipv6` 组合；缺省仍 TCP | 已实现、合入 master 并以 `portcheck-v0.3.0` 打标签发布；不传 `--udp` 时与 v0.2 拨号行为兼容（当时 envelope `version` 为 `0.3.0`，不新增 result 字段） |
| v0.3.1（已发布） | 无新 flag、无新 result 字段。取消时关闭 UDP 连接并按信号区分退出码；与取消交错的明确 UDP 拒绝仍为退出码 1 | 补丁；已合入 master 并以 `portcheck-v0.3.1` 打标签发布 |
| v0.4.0（已发布） | stdin 批处理：唯一位置参数 `-`，逐行读取显式 `host:port` / `[ipv6]:port`，串行探测；人类轨每目标一行列对齐、`-q` 每目标一行、`--json` 为 JSONL；新增 `error.code=io_error`（退出码 1） | 不新增 flag、不新增 result 字段；当时 envelope `version` 为 `0.4.0`；已合入 master 并以 `portcheck-v0.4.0` 打标签发布 |
| v0.4.1 | 无新 flag、无新 result 字段。单目标、`--help`、`-V`、用法 / 输入错误与 `-v` 诊断的输出写失败不再被忽略（§2.6）；批处理补上「短写且无错误」；`--help` 增加两条有成功结果的示例 | 补丁；输出流健康时 stdout / stderr 字节与退出码同 v0.4.0（只升版本号、帮助多两条示例）；envelope `version` 为 `0.4.1` |
| 之后 | 无既定计划 | 扫描器类能力（端口范围、CIDR、默认端口表、banner）、`--watch`、占用查询、并发批处理均为 §6 非目标，不是待办 |

v0.3 兼容说明：不传 `--udp` 时仍走 TCP（缺省 DualStack `tcp`；`--ipv4`/`--ipv6` 同 v0.2）。人类轨与 JSON `result` 字段集合与 v0.2 相同。后续扩展**不得**把本工具做成扫描器或占用查询器。

v0.4 兼容说明：不传 `-` 时，命令面、校验顺序、stdout/stderr 字节与退出码都与 v0.3.1 相同，只有 `-V` 与 envelope `version` 变为 `0.4.0`。v0.3.1 把单参数 `-` 当成非法 `host:port`（退出码 3）；v0.4 起它是批处理开关。`" - "` 这类 trim 后才像 `-` 的参数不是开关，仍按 `host:port` 解析（退出码 3）。

v0.4.1 兼容说明：输出流健康时，命令面、校验顺序、探测结果的 stdout/stderr 字节与退出码都与 v0.4.0 相同，只有 `-V` 与 envelope `version` 变为 `0.4.1`，`--help` 多出示例 9、10 并补充退出码说明。行为变化只出现在输出写失败时（§2.6）：原本误报 0 的路径改为 1；单目标的输出错误诊断统一成 `portcheck: 输出错误（io_error）：...`（v0.4.0 单目标只在 `--json` 写失败时写过不带 `（io_error）` 的同类行）。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `CheckReport`；批处理时为 JSONL（§2.5） |
| `-q, --quiet` | 只输出结果本身：stdout 仅输出 §2.3 的状态词（批处理时每个目标一行）；抑制 stderr 详细信息；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出拨号摘要（含 `tcp` / `tcp4` / `tcp6` / `udp` / `udp4` / `udp6`）；`-vv` 追加错误原文 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `--ipv4` | 仅 IPv4 拨号（§2.2.1） |
| `--ipv6` | 仅 IPv6 拨号（§2.2.1） |
| `--udp` | 一次性 UDP 探测（§2.2.2）。无短 flag（不实现 `-u`）。不提供 `--tcp`：TCP 是缺省 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `portcheck 0.5.0` |

**不提供 `--dry-run`**：portcheck 默认不修改系统状态，探测是只读 connect / 一次 UDP 数据报；`--dry-run` 无意义、不实现。

### 2.2 工具选项

| 选项 | 短 | 类型 | 默认 | 说明 |
|------|-----|------|------|------|
| `--timeout <duration>` | `-t` | duration | `3s` | 单次探测墙钟（TCP 拨号，或 UDP 的 dial+write+read）。批处理时每个目标独立计时，从该目标开始探测时起算。必须 `> 0`；`0` 或负值 → 退出码 **2**。非法格式 → 退出码 **3** |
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
- **通**：收到任意 UDP 应答（含 0 长度）→ `reachable=true`，`last_message=replied`，退出码 **0**（状态 `reply`）。
- **明确拒绝**：收到端口拒绝（Unix 常见 `connection refused`；Windows 常见 reset / forcibly closed）→ `reachable=false`，退出码 **1**（状态 `refused`）。
- **超时**：读截止到期且无应答 → `status=no_reply`，`reachable=false`，**`last_message=timeout`**，退出码 **1**。nmap 式 `open|filtered` 一律为「否」，**不得把超时当成功**。
- **取消**：探测尚未结束时 context 被取消（SIGINT/SIGTERM）必须立刻关闭套接字并返回，不得继续阻塞到原先的读截止。取消不是单次探测超时：退出码按信号为 **130 / 143**，不是 1，也不是 124。本端 Close / `SetDeadline` 造成的错误才按取消或超时归因；Read/Write 已经返回的明确拒绝（如 `connection refused`）仍是退出码 **1**，不得改写成 `interrupted` 或 `timeout`。
- 可与 `--ipv4` / `--ipv6` 组合：`udp` / `udp4` / `udp6`。
- `--udp` 是布尔 flag；不接受取值。不提供 `--tcp`。`--udp` 与 TCP **不是**两个位置参数。

### 2.3 探测规则

| status | 观察结果 | reachable |
|---|---|---|
| `open` | TCP 连接成功 | true |
| `reply` | UDP 收到应答，允许零字节 | true |
| `resolve_failed` | 解析器返回 `net.DNSError`，包括明确的解析超时或解析服务拒绝 | false |
| `refused` | 套接字明确报告连接拒绝，含 Windows UDP 发出后的读重置 | false |
| `timeout` | 拨号或 UDP 发送超时 | false |
| `no_reply` | UDP 发送成功，随后读超时 | false |
| `unreachable` | 其他失败，例如无路由或地址族不匹配 | false |

先检查取消，再区分解析错误、系统错误码和超时。Go 错误链中的 `ECONNREFUSED` 或 Windows `WSAECONNREFUSED` 表示拒绝。`WSAECONNRESET` 仅在 UDP 读阶段按端口拒绝处理。普通重置、无法识别的错误都不据消息文本判断原因。`last_message` 仅用于显示。

TCP（缺省，不传 `--udp`）：

- 满足（通）：TCP 三次握手成功，随后立刻关闭连接；**不发送应用数据**；`last_message=connected`。
- 不通：连接被拒绝、拨号超时、DNS 失败、无路由、网络不可达、强制族下无合适地址等。一律退出码 **1**。

UDP（`--udp`）：见 §2.2.2。DNS 失败、无路由、强制族下无合适地址等同样退出码 **1**，不是 4（主机解析失败是「这次探不通」，不是「参数所指资源缺失」）。

共同：

- 非法 `host:port` 语法、空主机、端口非整数或越界：输入无效（退出码 **3**），**不发起**探测。
- 不支持 `udp:` 方案前缀、Unix socket、裸主机名无端口、端口范围（`80-90`）、CIDR。
- 网络名：缺省 DualStack `tcp`；`--udp` → `udp`；叠加 `--ipv4`/`--ipv6` 见 §2.2.1。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例假定本机 TCP 端口 1 明确拒绝连接，UDP 端口 1 未应答。契约是命令行、输出结构与退出码。端口 **1**（TCPMUX）在本机通常未监听，示例 1–8 用它演示「不通」的输出形状；它不是确定性夹具，v0.4.1 起新增的行为断言一律用测试自己起的监听器（通）与「先监听再关闭」的端口（不通）。示例 9、10 写的是用户自己的监听端口 `8080`：测试取帮助里的原命令行，把 `8080` 换成本机受控监听端口、把 `127.0.0.1:1` 换成刚关闭的端口后实跑并断言结果。UDP「通」路径由自建应答桩覆盖，不把公网当门禁。

示例 1 — 一次检查关闭端口（`host:port`）：

```bash
portcheck 127.0.0.1:1
# → stdout: 127.0.0.1:1  refused  <elapsed>  <reason>
# → 退出码: 1
```

示例 2 — 主机与端口分开写：

```bash
portcheck 127.0.0.1 1
# → stdout: 127.0.0.1:1  refused  <elapsed>  <reason>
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
# → stdout: 127.0.0.1:1  refused  <elapsed>  <reason>
# → 退出码: 1
```

示例 6 — 强制 IPv6：

```bash
portcheck --ipv6 [::1]:1
# → stdout: [::1]:1  refused  <elapsed>  <reason>
# → 退出码: 1（本机无 IPv6 仍为不通=1；不把公网当门禁）
```

示例 7 — 一次性 UDP 探测（关闭/无应答端口）：

```bash
portcheck --udp 127.0.0.1:1
# → stdout: 127.0.0.1:1  no_reply  <elapsed>  timeout
# → 退出码: 1（ICMP 拒绝或 timeout 都是不通；不得把超时当成功）
```

示例 8 — stdin 批处理（v0.4；每行一个目标，`-q` 每个目标一行）：

```bash
printf '127.0.0.1:1\n[::1]:1\n' | portcheck -q -
# → stdout: refused
#           refused
# → 退出码: 1（任一不通即 1；本机无 IPv6 时 [::1]:1 仍为不通）
```

示例 9 — 检查自己正在监听的服务（v0.4.1；有结果的成功路径）：

```bash
portcheck 127.0.0.1:8080
# → stdout: 127.0.0.1:8080  open  <elapsed>
# → 退出码: 0（把 8080 换成你的服务端口；没有监听时通常为 refused / 1）
```

示例 10 — 混合批量（v0.4.1；一个在监听、一个没人监听）：

```bash
printf '127.0.0.1:8080\n127.0.0.1:1\n' | portcheck -
# → stdout: 127.0.0.1:8080  open            <elapsed>
#           127.0.0.1:1     refused         <elapsed>  <reason>
# → 退出码: 1（任一不通即 1；两行都写出）
```

`--ipv4` 与 `--ipv6` 同现、本机 UDP 应答成功路径、`--udp --ipv4`、字面量与族不匹配、批处理的人类轨 / JSONL / 坏行 / 取消等用例用测试覆盖，不全部写入 `--help`。

### 2.5 stdin 批处理（v0.4）

唯一位置参数**按字节恰好**是 `-` 时，从 stdin 逐行读取用户显式写出的目标，逐个**串行**探测。v0.1–v0.3.1 不读 stdin；不传 `-` 时 v0.4 也绝不读 stdin。

校验顺序（前者失败则不进入后者，不读 stdin、不探测）：

1. flag 解析（未知 flag、缺值 → **2**）；`--help` / `-V` 优先，直接输出并退出 **0**。
2. `--ipv4` 与 `--ipv6` 同现 → **2**。
3. 位置参数个数：缺省或多于两个 → **2**；位置参数多于一个且其中任一按字节恰好是 `-` → **2**。
4. `--timeout`：非法 duration → **3**；≤ 0 → **2**。
5. 读完 stdin 并校验**全部**行。全部通过后才开始第一次探测。

读取（生产入口 `os.Stdin`；测试注入 `io.Reader`）：

- LF 与 CRLF 都接受；最后一行可以没有换行。
- 只剥离输入开头的 UTF-8 BOM（U+FEFF）；其它位置的 BOM 原样留在行内（会成为坏行）。
- 按物理行计数（从 1 开始，含空行），逐行 `TrimSpace`，空行跳过。
- 保序，保留重复（同一目标出现两次就探两次）。
- 每行最多 1 MiB，去除开头 BOM 和行尾 LF / CRLF 后按原始字节计量，空白仍计入行长。
- 整份输入最多 16 MiB，包含 BOM、空行及换行符。最多 65536 个非空行，重复项各占一行。边界值允许；用 `io.LimitedReader` 最多多读 1 字节以区分 EOF 和截断。
- 超出任一上限立刻停止预检，返回 `io_error`，不回传前缀。
- 读取 I/O 失败（含上述超限）→ 退出码 **1**，`error.code=io_error`，`result=null`，一个都不探测。首个坏行先记录并继续读取；之后若读取失败，优先报告 `io_error`。

行语法：每行严格按单参数语法 `host:port` / `[ipv6]:port` 解析，复用单目标的 `ParseHostPort`（端口 1–65535，主机非空，IPv6 必须带方括号）。以下情况都会被拒绝。

- 非法 UTF-8、含 NUL；
- trim 后精确为 `-`（不递归再读 stdin）；
- trim 后行内仍含空白（`host port` 两段写法、`# 注释` 尾巴都在此拒绝；单目标的双参数写法不进入批处理）；
- 主机含 `*` 或 `?`（不做通配展开）；
- 主机含 `/`（不做网段 / CIDR，如 `10.0.0.0/24:80`）；
- 端口范围（`80-90`）、缺端口、IPv6 不带方括号等本来就无法通过 `ParseHostPort`。

全空（无任何非空行）或任一坏行 → 退出码 **3**，`error.code=invalid_input`，`result=null`；错误信息带**首个**坏行的物理行号（如 `stdin 第 3 行：...`）。合法前缀不得提前探测。

探测：每个目标复用单目标的 `core.Check` 与同一个 `CheckReport` 模型。`--timeout`、`--udp`、`--ipv4` / `--ipv6` 对每个目标都生效，`--timeout` 按目标独立计时。不通（拒绝、超时、DNS 失败等）后继续探测后面的目标。聚合：全部探测成功 → **0**；任一不通 → **1**。不并发，不去重，不重试。

在读取 stdin 之前开始监听中断。预检期间收到 SIGINT 或 SIGTERM 时，直接返回 **130 / 143**，Windows 仅支持 Ctrl+C，返回 **130**。不拨号、不输出部分结果或 JSON，普通文本模式在 stderr 写 `portcheck: interrupted`。Unix 对继承的阻塞描述符使用 `poll`，每次最多等 50 ms 再检查取消状态。Windows 通过关闭管道唤醒未完成的读取。读取同步执行，正常读完就撤销取消回调。

探测期间收到 SIGINT / SIGTERM 时关闭当前连接，正在探测的目标不写结果，后面的目标不再探测；已写出的行保留；退出 **130 / 143**（Windows 只有 Ctrl+C，恒为 130）。一次探测返回后若上下文已取消，同样不写该目标、不探测后项。

stdout 写失败（含启动前就已断开的管道；v0.4.1 起也含「短写且无错误」，见 §2.6）：不再探测后面的目标，stderr 写 `portcheck: 输出错误（io_error）：...`，退出 **1**；已写出的行保留，不重试写。Unix 上只在批处理运行期间把 SIGPIPE 交给 `signal.Notify`，写失败成为 EPIPE，进程不被信号 141 结束；返回前 `signal.Stop` 恢复默认处置。读取失败、坏行、`-` 与其它位置参数同用、批处理下的 `--timeout` 错误，写出时同样受此保护。这些错误要写入 stdout（`--json`）而 stdout 已断开时，退出 **1**（io_error）；人类轨错误只写 stderr，不因此改写退出码。

输出（批处理不论目标数，都用下面的形状）：

| 模式 | stdout |
|------|--------|
| 人类默认 | 每个目标一行：`<target>  <state>  <elapsed>[  <last_message>]`。`target` 列左对齐到本批最长规范化目标的宽度（按 Unicode 码点计，不计终端显示宽度），`state` 列左对齐宽 14（最长状态为 `resolve_failed`），`last_message` 只在探测失败时出现；行尾无多余空白 |
| `-q` | 每个目标一行，只有 §2.3 的状态词，与非空输入行一一对应 |
| `--json` | 每个目标一行紧凑完整 envelope（JSONL），字段与单目标相同。无数组包装，无末尾汇总。`--json` 优先于 `-q` |
| 尚未开始探测就出错 | 只输出**一个**错误 envelope（`--json` 时），与单目标错误相同的缩进格式，`result=null`；人类轨只写 stderr |

单目标 `--json` 仍是单个缩进 envelope，不改成 JSONL。`-v` 对每个目标在探测前向 stderr 写一行拨号摘要，`-vv` 在探测后追加一行耗时；`-q` / `--json` 抑制它们。

人类轨示例（本机监听 + 关闭端口）：

```
127.0.0.1:50123  open            1.1ms
127.0.0.1:1      refused         1.3ms  connection refused
[::1]:1          refused         0.9ms  connection refused
```

### 2.6 输出写失败（v0.4.1）

v0.4.0 只有批处理检查 stdout 写入结果。单目标的人类轨 / `-q` 结果行、`--help`、`-V` 的写入错误被丢弃；单目标 `--json` 写失败只写一行诊断却仍返回探测的退出码。结果是「探测通、结果没写出去」仍然退出 0。v0.4.1 把同一处理补到所有路径，不改变任何输出流健康时的行为。

写失败的定义：`Write` 返回错误，或返回的字节数小于请求而没有错误（短写）。两条流各自在进程入口包一层 `internal/cliio.ResultWriter`（首错闩锁；短写记为 `io.ErrShortWrite`），全部路径共用，不再逐个调用点判断。

共同规则：

- 某条流第一次写失败后，本进程不再向它写任何字节：不重试、不补写剩余内容、不向 stdout 追加第二份 JSON；已部分写出的字节保留。
- stdout 写失败时，向 stderr 写**一次** `portcheck: 输出错误（io_error）：<原因>`。stdout 上不出现 `io_error` envelope（写不出去）。
- stderr 自己写失败后不再写 stderr，包括上面这行诊断；不递归、不重试、不改写到 stdout。
- 退出码：原本为 **0** 的结果，只要 stdout 或 stderr 有过写失败，改为 **1**。原本非零的退出码与信号退出码保持不变。唯一例外是 v0.4.0 已有的批处理契约：批处理下「尚未探测就出错」的 `--json` envelope 写不出去时为 **1**（§2.5）。

| 场景 | 流健康 | stdout 写失败 | 只有 stderr 写失败 |
|------|--------|---------------|--------------------|
| `--help` / `-V` | 0 | **1** | 不写 stderr，不适用 |
| 单目标通（人类轨 / `-q` / `--json`） | 0 | **1** | 仅 `-v` / `-vv` 才写 stderr：**1**，结果行照常写到 stdout |
| 单目标不通 | 1 | 1 | 1 |
| 单目标用法 / 输入错误（`--json` 才写 stdout） | 2 / 3 | 2 / 3（诊断一次） | 2 / 3 |
| 批处理全部通 | 0 | **1**，不再探测后项（§2.5） | 仅 `-v` / `-vv`：继续探测并写完 stdout，最后 **1** |
| 批处理任一不通 | 1 | 1，不再探测后项 | 1 |
| 批处理尚未探测就出错，`--json` | 1 / 2 / 3 | **1**（既有契约，§2.5） | 1 / 2 / 3 |
| 批处理尚未探测就出错，人类轨（只写 stderr） | 1 / 2 / 3 | 不写 stdout，不适用 | 1 / 2 / 3 |
| 已收到 SIGINT / SIGTERM | 130 / 143 | 130 / 143 | 130 / 143 |

两条流同时失败按「stdout 写失败」列取退出码，诊断行写不出去也不再尝试。`-v` / `-vv` 是用户显式要的诊断，写不出去且原本为 0 时算失败；`错误：` 行与 `interrupted` 行写失败不改变已有的非零退出码。

平台差异（分别验收，不统一成一个数）：

- Windows 没有 SIGPIPE。stdout / stderr 是已断开的管道时 `Write` 返回错误，按上表处理。
- Unix 批处理（参数里有 `-`）期间接管 SIGPIPE（§2.5），断管成为 EPIPE，按上表处理，进程不被信号结束。
- Unix 单目标、`--help`、`-V`（参数里没有 `-`）**不接管** SIGPIPE，沿用 v0.1 以来的系统默认：向已断开的 stdout / stderr 管道写入时进程被 SIGPIPE 结束（shell 看到 141），来不及追加写失败诊断，也不会是 0；用法 / 输入错误在写 stdout 前已经写出的原始 stderr 诊断保留。本版不改这一点。其它能返回给进程的写错误（磁盘满 `ENOSPC`、`/dev/full`、`EIO` 等）按上表处理。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | TCP 可连接，或 UDP 收到应答；批处理时全部目标都通。结果（或 `--help` / `-V` 文本、`-v` 诊断）必须已写出，否则为 1（§2.6） |
| 1 | 一般性失败 / 结果为否 | 本次探测不通（TCP 拒绝/超时；UDP ICMP 不可达/明确拒绝；UDP 超时 `last_message=timeout`；DNS 失败、无路由、强制族下无合适地址等）；批处理时任一目标不通；批处理读取 stdin 失败（包括超限）或 stdout 写失败（`io_error`）；原本为 0 的任何路径遇到 stdout / stderr 写失败（§2.6） |
| 2 | 用法错误 | 未知 flag、缺参数、多余参数、`--timeout` ≤ 0、`--ipv4` 与 `--ipv6` 同现、`-` 与其它位置参数同用 |
| 3 | 输入无效 | duration 无法解析、host:port 语法/端口非法、空主机；批处理 stdin 全空或含坏行（错误带首个坏行号） |
| 4 | 资源不存在 | **不占用**：DNS 失败视为不通（1） |
| 5 | 权限不足 | **不占用**（connect / 一次 UDP 无独立权限码） |
| 10–63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | **预留不占用**：单次探测超时走 1，与 waitx 等待超时区分；批处理也没有总时限 |

信号处理：收到 SIGINT/SIGTERM 时停止探测并立刻关闭连接，退出 130 / 143（shell 惯例）。必须保留具体信号，不得把 SIGTERM 记成 SIGINT。批处理时不再探测后面的目标，已写出的行保留。`--help` / `-V` 优先于 `--ipv4`/`--ipv6` 互斥检测与批处理校验。Unix 单目标向已断开的管道写入时被 SIGPIPE 结束（§2.6），那不是本表里的退出码。

批处理各退出码：全部探测成功 → 0；任一不通 → 1；读 stdin 失败或 stdout 写失败 → 1（`io_error`）；`-` 与其它位置参数同用、`--timeout` ≤ 0、`--ipv4` 与 `--ipv6` 同现 → 2（不读 stdin）；非法 duration → 3（不读 stdin）；stdin 全空或含坏行 → 3（零探测）；SIGINT / SIGTERM → 130 / 143。

输出写失败各退出码见 §2.6 的表。

v0.4 实际可能出现的退出码：**0、1、2、3、130、143**。退出码 4、5、124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"portcheck"`。本版 **不** 在 `result` 中新增 `family` / `network` / `protocol` 字段。

不通（`portcheck --json 127.0.0.1:1`）：

```json
{
  "tool": "portcheck",
  "version": "0.5.0",
  "command": "portcheck",
  "ok": false,
  "result": {
    "host": "127.0.0.1",
    "port": 1,
    "target": "127.0.0.1:1",
    "reachable": false,
    "status": "refused",
    "elapsed_ms": 15.4,
    "timeout_ms": 3000,
    "last_message": "connection refused"
  },
  "error": {
    "code": "unreachable",
    "message": "127.0.0.1:1 refused (connection refused)"
  }
}
```

通（本机 TCP 监听，`ok=true`，`error` 为 `null`）：

```json
{
  "tool": "portcheck",
  "version": "0.5.0",
  "command": "portcheck",
  "ok": true,
  "result": {
    "host": "127.0.0.1",
    "port": 54321,
    "target": "127.0.0.1:54321",
    "reachable": true,
    "status": "open",
    "elapsed_ms": 1.2,
    "timeout_ms": 3000,
    "last_message": "connected"
  },
  "error": null
}
```

UDP 收到应答时 `status=reply`，`last_message=replied`。成功发送后读超时为 `status=no_reply`，`reachable=false`，`last_message=timeout`，退出码 1。

用法 / 输入错误：`result` 为 `null`，`error.code` 为 `usage_error` / `invalid_input`。批处理读取 stdin 失败：`result` 为 `null`，`error.code` 为 `io_error`。

批处理 `--json`（JSONL，每个目标一行紧凑 envelope，字段同上）：

```
{"tool":"portcheck","version":"0.5.0","command":"portcheck","ok":true,"result":{"host":"127.0.0.1","port":50123,"target":"127.0.0.1:50123","reachable":true,"status":"open","elapsed_ms":1.1,"timeout_ms":3000,"last_message":"connected"},"error":null}
{"tool":"portcheck","version":"0.5.0","command":"portcheck","ok":false,"result":{"host":"127.0.0.1","port":1,"target":"127.0.0.1:1","reachable":false,"status":"refused","elapsed_ms":1.3,"timeout_ms":3000,"last_message":"connection refused"},"error":{"code":"unreachable","message":"127.0.0.1:1 refused (connection refused)"}}
```

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `CheckReport`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `host` | string | 非空 | 解析后的主机（IPv6 不含方括号） |
| `port` | integer | 非空 | 1–65535 |
| `target` | string | 非空 | 规范化 `host:port`（IPv6 为 `[addr]:port`） |
| `status` | string | 非空 | 探测结果，七种取值见 §2.3 |
| `reachable` | bool | 非空 | 是否探测通（TCP 可连或 UDP 收到应答） |
| `elapsed_ms` | float | 非空 | 本次探测墙钟（毫秒） |
| `timeout_ms` | float | 非空 | 配置的探测超时 |
| `last_message` | string | 非空 | 简短说明（`connected` / `replied` / `connection refused` / `timeout` 等） |

本版不新增 `family` / `network` / `protocol` 字段。传输层与强制族只影响探测，不改变 result 形状。

### 4.3 错误码（error.code）

`unreachable` · `usage_error` · `invalid_input` · `io_error`（v0.4）

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `unreachable` | 1 | 本次探测不通（含 UDP 超时） |
| `usage_error` | 2 | flag / 参数个数 / `--timeout` ≤ 0 / `--ipv4` 与 `--ipv6` 同现 / `-` 与其它位置参数同用 |
| `invalid_input` | 3 | duration / host:port / 端口无法解析；批处理 stdin 全空或含坏行 |
| `io_error` | 1 | 批处理读取 stdin 失败（envelope 写出）。stdout 写失败没有 envelope，只在 stderr 写一次 `portcheck: 输出错误（io_error）：...`；此时退出码按 §2.6（原本为 0 → 1，原本非零保持，批处理尚未探测就出错的 `--json` → 1） |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 一行：`<target>  <status>  <elapsed>  [<last_message>]`；`-q` 时仅输出状态词；批处理每个目标一行（§2.5，列对齐） | `-v`/`-vv` 拨号摘要；用法/输入/读取错误 |
| `--json` | 单个缩进 envelope；批处理为 JSONL | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内；stdout 写失败时写 stderr |
| 任一模式下 stdout 写失败 | 不再写（§2.6） | 一次 `portcheck: 输出错误（io_error）：...` |

不通时人类轨仍在 **stdout** 写结果行（检查类工具的结果就是通/不通），退出码 1。颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 名称和地址先按 §2 进行语法检查，主机名解析与连接仍走 Go `net.Dialer`。
- 换行：本工具不读文件内容；批处理 stdin 接受 LF 与 CRLF（只剥离开头 UTF-8 BOM）；命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。stdin 按 UTF-8 字节读取，不按控制台代码页转码；非法 UTF-8 行是坏行。
- 跨平台显式用例：IPv4 `127.0.0.1:port`、IPv6 `[::1]:port`（若本机可监听）、`host port` 两参数形式、`--ipv4` 本机回环、`--udp` 本机应答桩。某平台 Listen 失败则跳过该条并注明，不得用公网替代。
- 时钟与网络均为 I/O：单测可注入拨号函数；命令级测试用本机监听端口、关闭端口与 UDP 应答桩。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

非扫描器（整组永久非目标；stdin 批处理也不得变相实现）：

- ❌ 不做端口扫描、端口范围、网段/CIDR、默认端口表、服务指纹 / banner。
- ❌ 不做批处理并发（无 `--jobs`）、目标去重、重试、总时限；不展开通配，不从文件 / 配置读目标（只读 stdin）。
- ❌ 不做 Unix socket、SCTP。一次性 `--udp` 已交付，但不做 UDP 扫描或多包探测。

其它：

- ❌ 不做 `--watch` / 轮询常驻（那是 waitx 的等待模型 + 将来 watch 类工具）。
- ❌ 不做「谁占用了端口」（`ss` / `netstat` / PID 反查；那是 ownx）。
- ❌ 不做 HTTP/TLS 探活（那是 waitx `http`）。
- ❌ 不做等到端口可连（那是 `waitx tcp`）。
- ❌ 不做配置文件、man 页、shell 补全（仅 `--help`）。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。
- ❌ 不把公网主机或真实互联网当测试门禁。
- ❌ 不实现短 flag `-4` / `-6` / `-u`，不提供 `--tcp`。
- ❌ 不改 dnsx / waitx，不把 dnsx 的批处理读取代码抽成共享库。

v0.3 交付 `--udp`、v0.4 交付 stdin 批处理；二者不再列为非目标。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx / waitx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `net` | TCP dial / UDP 一次数据报 | 标准库 | — | `Dialer` + 超时；`tcp` / `tcp4` / `tcp6` / `udp` / `udp4` / `udp6` | N/A |
| `time` | duration 解析、墙钟 | 标准库 | — | 与 waitx 同一 duration 方言 | N/A |
| `context` | 单次探测取消 | 标准库 | — | `WithTimeout` | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 waitx；批处理 JSONL 用同一 Encoder 不设缩进 | N/A |
| `bufio` / `unicode/utf8` | v0.4 stdin 逐行读取、1 MiB 行上限、UTF-8 校验 | 标准库 | 复用 dnsx 的 `ReadNames` | 行为对齐 dnsx §2.5，但在 portcheck 内单独实现，不抽共享包（不改 dnsx） | N/A |
| `net/netip` / `io.LimitedReader` | IP 校验与输入总字节上限 | 标准库 | — | 不自行实现地址解析 | N/A |
| `golang.org/x/sys/unix` | 取消阻塞 stdin 读取 | 仓库已有 v0.50.0 | 后台读取协程 | `poll` 避免中断后留下阻塞协程 | BSD-3-Clause |
| `os/signal` / `syscall` | 取消；Unix 批处理期间接管 SIGPIPE | 标准库 | — | 与 dnsx 批处理同一做法 | N/A |
| `internal/cliio`（本仓库） | v0.4.1：`ResultWriter` 首错闩锁与短写判定 | 仓库内既有包 | 在 portcheck 内再写一份 | Go 线已有且有单测的小组件（Driftx / Dnsx 在用）；只取闩锁，诊断文本与退出码矩阵仍由 portcheck 自己决定（§2.6），不照搬其它工具「非零一律保留」的适配器 | N/A |

不引入 Cobra、扫描库、pcap。v0.4 / v0.4.1 不新增任何外部依赖，不改 `go.mod`；v0.4.1 只引用 `internal/cliio`，不修改它。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.3 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 改 | `--version` 升到 `0.3.0`；追加本机 UDP 应答桩 `--udp`。|
| `README.md` | 改 | 工具状态表 portcheck 行升到 v0.3.0（目录登记，不改已发布工具行为） |
| `docs/conventions.md` | 不改 | §5 已列举 `cmd/portcheck` |
| `xutils-go/internal/*` 共享提取 | 不提取 | 不改 waitx / dnsx / ownx |

v0.3.1 只把 `scripts/smoke.ps1` 里 portcheck 的 `-V` 与 `--json` `version`、以及 `README.md` 的 portcheck 行升到 `0.3.1`。不改 `go.mod`，不新增 smoke 用例。

不改 waitx / retryx / sizex / dnsx / ownx 行为与 golden。

## 8. 发布配置（Go 线）

发布目标为 Windows x64 和 Linux x64。按[Go 质量检查](../development/go-quality.md)在目标平台验证。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/portcheck.exe ./cmd/portcheck
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/portcheck     ./cmd/portcheck
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `portcheck.exe` |
| `linux-x64` | `portcheck` |

- 源码版本 `0.5.0`。保留附注标签 `portcheck-v0.4.1` 等已有 `portcheck-v0.*` 标签。
- `-V/--version` 输出 `portcheck 0.5.0`。
- 项目位置：`xutils-go/cmd/portcheck/` + `xutils-go/internal/portcheck/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 waitx：`cli` 装配 pflag / 颜色 / 调度；`core` 解析目标与探测（可注入 `DialFunc`，`Options.Network` 为 `tcp` / `tcp4` / `tcp6` / `udp` / `udp4` / `udp6`）；`output` 只渲染 `CheckReport`。
- 核心解析纯函数化并单测；真实 `net.Dial` 与本机 `Listen` / UDP 应答桩是 I/O，单独覆盖。
- 命令级：`os/exec` 构建产物 + 进程内 `cli.Run`；人类轨与 `--json` 双覆盖。
- `--help` 十条示例均有对应测试；示例 9、10 用受控监听器断言有结果的成功路径与混合批量（§2.4）。
- 输出写失败（v0.4.1，§2.6）：进程内用受控 writer 覆盖立即失败、部分写入后报错、短写且无错误、两条流同时失败、已有业务退出码；断言底层流在首错后不再被调用。优化产物另用真实 OS 管道与本机监听器验证，矩阵见 §9.2。
- 批处理（v0.4）：CLI 内部入口可注入 stdin、拨号、时钟与信号源；坏行 / 全空 / 读取错误用注入拨号计数器证明零探测；BOM、CRLF、空行、重复行、IPv6 方括号；本机监听器 open + 「先监听再关闭」端口 refused 混合聚合为 1；UDP 用 udptest 桩；取消后不再探测剩余目标（进程内注入信号源，Unix 另实发 SIGINT/SIGTERM 区分 130/143）；stdout 断管 → io_error/1；人类轨、`-q`、JSONL 三种输出用注入拨号与时钟做字节级 golden。
- `--ipv4` 与 `--ipv6` 同现：退出码 2，不得探测。
- UDP 超时注入测试断言 `last_message=timeout` 且退出码 1。本机关闭 UDP 端口只断言退出 1（ICMP 与 timeout 都是「否」）。
- context 取消必须打断 UDP Read/Write（关闭连接），不能只依赖最初的 `SetDeadline`。
- CLI 保留收到的具体信号并交给 `ExitCodeForSignal`；禁止固定传 `os.Interrupt`。Unix 上 SIGINT=130、SIGTERM=143 须实跑进程信号；未实跑不得记为已验证。
- 跨平台显式用例：IPv4 环回、两参数形式、关闭端口 1、本机 TCP 监听成功路径、`--ipv4` 本机回环、`--udp` 本机应答桩；IPv6 `::1` 在 Listen 失败时跳过。

v0.3 已交付 §2.0「v0.3」行：`--udp`。v0.3.1 不新增命令面，只收束已写入的取消关闭与交错拒绝。v0.4.0 交付 §2.5 stdin 批处理，以此判定本版完成；`--watch`、占用查询、端口范围、banner、并发不得以「顺便」名义进入本版。v0.4.1 只交付 §2.6 与两条成功路径帮助示例，以 §9.2 判定完成。

### 9.1 0.4 完整包双平台专项维护验收

2026-11-23 专项补充可重复的进程验收，不改变0.4.0能力、JSON、退出码及默认值。`PORTCHECK_TEST_BINARY` 指定绝对优化产物路径时，进程测试显式使用该产物；未设置仍按原测试构建。`PORTCHECK_EVIDENCE_DIR` 可保存每次专项进程参数、输入、双流、退出码及SHA；这是测试入口，不是产品flag或环境契约。

`release_contract_test.go` 使用localhost TCP/UDP服务器记录实际探测次数、应用字节和时间，覆盖双地址族/两种参数、全部帮助例、stdin完整预检、物理行号/BOM/换行/TrimSpace/坏输入、恰好/超过1MiB、串行保序重复、独立timeout、双轨和流抑制、真实断管及首行保留。Linux实发INT/TERM，Windows在专有隐藏控制台实发Ctrl+C；当前目标被取消不输出、后项目标零探测。UDP连接关闭内部因果由注入连接测试证明，真实进程另验证及时退出和后项零探测；不混称远端可直接观察UDP Close。颜色TTY选择和任意Reader错误优先使用注入证据，实际优化产物覆盖非TTY、NO_COLOR、--no-color与双流。

按[Go 质量检查](../development/go-quality.md)核对优化构建、冒烟测试、信号、断管和并发行为。IPv6 必须使用真实 IPv6 回环连接。

### 9.2 0.4.1 输出写失败验收矩阵

「受控 writer」指进程内 `run` 注入的 `io.Writer`；「优化产物」指 `PORTCHECK_TEST_BINARY` 指定的本次 `-trimpath -ldflags="-s -w"` 构建，用真实 OS 管道 / 设备与本机监听器。通与不通的目标都由测试自己起（监听中的端口；先监听再关闭的端口），不依赖端口 1。

受控 writer（双平台同一组断言）：

| 路径 | stdout 立即失败 / 部分写入后报错 / 短写无错误 | 只有 stderr 失败 | 两条流都失败 |
|------|----------------------------------------------|------------------|--------------|
| 单目标通：人类轨、`-q`、`--json` | 1；诊断一次；stdout 底层只被调用一次 | `-v` / `-vv`：1，结果行完整，stderr 底层只被调用一次 | 1；两条流各只被调用一次 |
| 单目标不通：三种模式 | 1；诊断一次 | 1 | 1 |
| `--help`、`-V` | 1；诊断一次；不补写剩余帮助 | 不适用 | 1 |
| 单目标用法错误 `--json`（缺参数、多余参数、未知 flag、`--ipv4 --ipv6`、`--timeout 0s`） | 2；诊断一次；零拨号 | 2；首行之后不再写 | 2 |
| 单目标输入错误 `--json`（坏 `host:port`、坏 duration） | 3；诊断一次；零拨号 | 3 | 3 |
| 批处理结果行：人类轨、`-q`、JSONL | 1；不再探测后项；已写行保留（短写无错误为本版新增） | `-v`：全部探测并写完 stdout，最后 1 | 1 |
| 批处理尚未探测就出错 `--json` | 1（既有契约，含短写无错误） | 1 / 2 / 3 | 1 |
| 批处理尚未探测就出错，人类轨 | 不写 stdout：2 / 3 | 2 / 3 | 2 / 3 |
| 探测中收到信号 | 130 / 143 | 130 / 143 | 130 / 143 |

优化产物（分平台断言，不统一成一个数）：

| 场景 | Windows | Linux |
|------|---------|-------|
| 单目标通 / 不通、`--help`、`-V`：stdout 是启动前读端已关闭的管道 | 退出 1，stderr 恰好一行 `输出错误（io_error）`；通的目标确实被探测了一次 | 进程被 SIGPIPE 结束（不是 0，也不是退出码 1），stderr 无诊断；通的目标确实被探测了一次 |
| 单目标 `--udp` 通：收到探测包后先关读端、再放行应答 | 退出 1，诊断一次 | 被 SIGPIPE 结束 |
| 单目标用法 / 输入错误 `--json`：stdout 读端已关闭 | 2 / 3，原始错误诊断后追加一次写失败诊断 | 被 SIGPIPE 结束；只保留先前写出的原始错误诊断，不追加写失败诊断 |
| 单目标通 / 不通、`--help`、`-V`：stdout 为 `/dev/full` | 无此设备，不适用 | 退出 1，诊断一次 |
| 单目标用法 / 输入错误 `--json`：stdout 为 `/dev/full` | 不适用 | 2 / 3，诊断一次 |
| 单目标通 `-v`：stderr 写失败（Windows 已关闭的管道；Linux `/dev/full`） | 退出 1，stdout 有完整结果行 | 退出 1，stdout 有完整结果行 |
| 两条流都写失败（同上介质） | 退出 1 | 退出 1 |
| 批处理断管、预检断管、信号、TCP/UDP、超时、错误优先级 | 既有 `release_contract_test.go` 等回归保持通过 | 同左，另含实发 INT / TERM 与批处理 SIGPIPE 接管 |

断管时序固定方式：读端在子进程启动前关闭，或在探测包到达之后、应答放行之前关闭；两种方式下结果行都不可能已经成功写出。Windows 以「诊断行存在」、Linux 以「终止信号是 SIGPIPE」或 `/dev/full` 的诊断行证明失败确实发生在写结果时。
