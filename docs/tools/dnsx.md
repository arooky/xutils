# dnsx — 一次 DNS 解析解释器

> 状态：v0.11.1 定稿 · 技术栈：Go · 版本目标：0.11.1
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线 · 日期：2026-11-18
> 分期依据：v0.8 已发布 `--type PTR`。v0.9 只做 **`--type SOA`**：权威记录。JSON `records[]` 含 `mname` / `rname` / `serial` / `refresh` / `retry` / `expire` / `minimum`（同源人类轨一行）。系统通道与 `--server` 通道都生效。缺省仍 A+AAAA，与 v0.8 兼容。SOA 不可与 A/AAAA/MX/TXT/NS/CNAME/PTR 组合。不做 ANY、TTL 百科。不改 portcheck。**v0.9.1 不新增 flag**：`--server` 每次报文交换使用剩余墙钟，比较与 `--repeat` 的后续轮次不再重新拿到库默认 2 秒读写上限。不改 `go.mod`。**v0.10 只做 stdin 串行批量**：唯一位置参数 `-` 逐行读取显式名字，每名复用一次 `Lookup`。不做扫描、域名发现，也不与显式 `--repeat` / `--compare-system` 同用。**v0.11 只给这份显式清单加 opt-in `--jobs`**：默认仍串行；输出顺序与 v0.10 一致。不做 ANY、TTL 百科、缓存转储、域名发现、网段扫描。
> dnsx 是 Go 项目（`xutils-go/`）的第五个工具，与 waitx / retryx / sizex / portcheck 同线。落地路径：`cmd/dnsx` + `internal/dnsx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。命令名是 **dnsx**（不是早期方案档里的 dnsx-lite）。`docs/conventions.md` §5 示例目录已写 `cmd/dnsx`，与本裁决一致。

## 1. 一句话定位

dnsx 对用户**明确指定**的主机名做 DNS 解析，默认查询 A 与 AAAA 并报告墙钟耗时；可用 `--type` 改为 MX / TXT / NS / CNAME / PTR / SOA。缺省走系统解析器；`--server <host-or-ip>` 改为对该服务器发查询（默认端口 53）。加 `--compare-system` 时（必须同时有 `--server`）比较两侧所求类型的 RDATA 集合。加 `--cname` 时（缺省关）在 A/AAAA 的 `--server` 查询上按顺序列出 Answer 里的 CNAME 链。加 `--repeat <n>` 时对同一查询连续做 n 次，检查各次 RDATA 集合是否一致。加 `--ttl` 时（必须同时有 `--server`）把每条所求类型 RR 的 TTL 秒写入输出。位置参数恰好是 `-` 时，从 stdin 逐行读取显式名字并查询；默认串行，`--jobs <n>` 时最多 n 个名字同时查询，输出仍按输入顺序。**不是 dig/nslookup 全家桶**，默认不修改系统状态。

核心边界（防止功能膨胀）：

- 缺省只做「解释这一次系统解析器给出的记录」；加 `--server` 时对该服务器发最小查询报文，仍只解释所求类型，不做区域传送、不做扫描。
- 默认仍是 A+AAAA，与 v0.1–v0.8 兼容；`--type` 可收窄到 A 或 AAAA，或改为 **MX / TXT / NS / CNAME / PTR / SOA**（每次一种）。`--type` 对系统通道与 `--server` 通道同样生效。不做 ANY。`--type PTR` 只做反向解析：不把默认 A/AAAA 通道上的 IP 字面量改成自动 PTR。`--type SOA` 只解释权威记录字段，不跟 NS、不做区域传送。
- `--cname` 缺省关：不改变 v0.4 人类轨行数。只从 `--server` 通道 A/AAAA 查询的 Answer 抽链；`records` 仍只含所求类型。系统 `LookupIP` 不暴露 Answer，无 `--server` 时开 `--cname` 不报错、不增行、JSON 省略 `cname`。
- `--compare-system` 只比较所求类型的 RDATA 集合，不比较 CNAME 链、不比较 TTL。
- `--repeat` 缺省不加：不改变 v0.5 单次查询。连续 n 次只比较所求类型 RDATA 集合，不比较 CNAME 链、不比较 TTL；不是负载发生器，不是网段扫描。
- `--ttl` 缺省不加：不改变 v0.6 JSON（无 `ttl` 字段）与人类轨行内容。只记录 `--server` Answer 里所求类型 RR 的 TTL 秒；不解释缓存剩余、不做缓存转储。系统解析器通常拿不到 TTL：无 `--server` 却传 `--ttl` 是用法错误（**2**），不编造。
- 主机名必须由用户给出；不猜测搜索域以外的默认名，不从 `/etc/hosts` 之外发明记录。stdin 批量只接受清单里的显式名字，不发现、不扫描。`--jobs` 只提高这份清单的查询并发，不去重、不扩名。
- DNS 是 I/O，不是纯函数；测试用本机 `localhost`、RFC 2606 `.invalid`、可注入查找，以及**自建/注入的 DNS 应答桩**（含 CNAME 夹具、按次变化的 repeat 夹具、PTR 反向夹具与 **已知 SOA** 夹具）。禁止拿真实公网当门禁。stdin 也是 I/O，测试注入 reader。

### 1.1 与 portcheck / waitx 的分界

| | dnsx | portcheck | waitx |
|--|------|-----------|-------|
| 动作 | 立刻查名字；可选比较系统 vs 指定服务器、连续 n 次比 RDATA，或记录 `--server` RR 的 TTL 秒 | 立刻探一次 TCP | 等到条件成立 |
| 目标 | 主机名 → A/AAAA 或 MX/TXT/NS/CNAME/PTR/SOA | `host`+`port` | `file` / `tcp` / `http` |
| 无结果 | NXDOMAIN 为 **4**；无记录为 **1**；比较 / `--repeat` 集合不同为 **1** | 不通为 **1** | `--once` 为 1；等待超时 **124** |
| 超时 | 本次查找撞墙钟为 **124** | 拨号超时仍为 **1** | 总等待耗尽为 **124** |

脚本里「这个名字现在解析成什么」「系统解析器与这台服务器是否给出同一组记录」或「连续几次查询是否给出同一组记录」用 dnsx；「这个端口现在通不通」用 portcheck。不改 portcheck / waitx。

### 1.2 对标与取舍

| 工具 | 核心能力 | dnsx 采纳 | dnsx 不采纳 |
|------|----------|-----------|-------------|
| `getent hosts` / `nslookup` 默认 | 系统解析器给出地址 | 系统 `net.Resolver`、A/AAAA、耗时 | 交互式 nslookup |
| `dig` | 任意 RR、指定服务器、trace | 人类轨解释一次查询；**v0.3 采纳 `--server`**（默认 UDP/53）；**v0.4 采纳 `--compare-system`**；**v0.5 采纳 Answer 里的 CNAME 链展示与 `--type CNAME`**；**v0.6 采纳 `--repeat` 连续查询并比较 RDATA**；**v0.7 采纳 RR 上的 TTL 秒（opt-in `--ttl`）**；**v0.8 采纳 `--type PTR` 反向解析**；**v0.9 采纳 `--type SOA` 权威记录字段** | `+trace`、AXFR、DNSSEC、ANY、TTL/缓存百科 |
| `host` | 简短 A/AAAA/MX | 简短记录列表；MX/TXT/NS；CNAME 类型与链（opt-in）；可选 TTL 秒；PTR 反向解析；SOA 权威字段 | TTL 百科、默认展开链 |

入口形态（conventions §1.1）：只有一个核心动作——「解释该名字的解析」（比较、链展示、连续查询、TTL 秒、stdin 逐行批量与 `--jobs` 是同一动作上的修饰），故 **平坦式**（无子命令）。`name` 是名词参数；`-` 表示名字来自 stdin。`--compare-system` / `--cname` / `--repeat` / `--ttl` / `--jobs` 是修饰，不是第二套动词。

## 2. 命令面

```
dnsx [选项] <name>
dnsx [选项] -
```

`command` 字段恒等于工具名 `dnsx`（对齐 sizex / retryx / waitx / portcheck / timex 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| 单参数 `<name>` | 非空主机名或 IP 字面量；UTF-8；允许尾点 FQDN。不是恰好 `-` |
| 恰好 `-` | stdin 批量（§2.5）。不把 `-` 当作主机名 |
| 缺省 / 多余 | 用法错误（退出码 **2**）。`-` 与其它位置参数同时出现仍是多余参数 |

IP 字面量（如 `127.0.0.1`、`::1`）在缺省 A/AAAA（及 `--type A` / `--type AAAA`）时交给当前通道：系统解析器通常原样返回为对应类型记录；`--server` 则对该服务器查询该字面量。**不**把 IP 字面量在默认 A/AAAA 通道改成自动 PTR。仅 `--type PTR` 时把 IP 字面量写成对应 arpa 名再查。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 一次系统解析；默认 A+AAAA；`--type` 仅 A/AAAA；`--timeout`；JSON 机器轨 | 最小可用集；已实现、合入 master 并以 `dnsx-v0.1.0` 打标签发布 |
| v0.2（已发布） | `--type` 增加 MX / TXT / NS（仍走系统 `net.Resolver`） | 已实现、合入 master 并以 `dnsx-v0.2.0` 打标签发布 |
| v0.3（已发布） | `--server <host-or-ip>`：对该服务器发查询，默认端口 53；缺省不加 `--server` 仍走系统解析器；已有 `--type` 对新通道同样生效 | 已实现、合入 master 并以 `dnsx-v0.3.0` 打标签发布 |
| v0.4（已发布） | `--compare-system`：必须同时给 `--server`；比较系统解析器与指定服务器所求类型的 RDATA 集合；相同退出 **0**、不同退出 **1** | 已实现、合入 master 并以 `dnsx-v0.4.0` 打标签发布 |
| v0.5（已发布） | `--cname`（缺省关）：A/AAAA + `--server` 时按顺序列出 Answer 中的 CNAME 链；JSON `cname[]` 未开 flag 则省略。`--type CNAME`：只查 CNAME、不跟 A | 已实现、合入 master 并以 `dnsx-v0.5.0` 打标签发布 |
| v0.6（已发布） | `--repeat <n>`：对同一查询连续做 n 次（n≥2）；比较各次所求类型 RDATA 集合；全部相同退出 **0**、有次不同退出 **1**；JSON `attempts[]` / `match`。缺省不加，与 v0.5 单次查询兼容 | 已实现、合入 master 并以 `dnsx-v0.6.0` 打标签发布 |
| v0.7（已发布） | `--ttl`：`--server` 通道把每条所求类型 RR 的 TTL（秒）写入 JSON `records[].ttl`，人类轨在 value 旁打印 `ttl=<n>`。缺省不加，与 v0.6 无 `ttl` 字段兼容。无 `--server` 却传 `--ttl` → **2** | 已实现、合入 master 并以 `dnsx-v0.7.0` 打标签发布 |
| v0.8（已发布） | `--type PTR`：反向解析。查询名可以是已是 `*.in-addr.arpa` / `*.ip6.arpa` 的名字，或 IPv4/IPv6 字面量（写成对应 arpa 名再查）。JSON `records[].value` 为 PTR 目标域名。系统通道与 `--server` 通道都生效。缺省仍 A+AAAA | 已实现、合入 master 并以 `dnsx-v0.8.0` 打标签发布 |
| v0.9（已发布） | `--type SOA`：权威记录。JSON `records[]` 含 `mname` / `rname` / `serial` / `refresh` / `retry` / `expire` / `minimum`（`value` 为同源规范 RDATA 一行）。系统通道与 `--server` 通道都生效。缺省仍 A+AAAA。SOA 不可与其它类型组合 | 已发布 `dnsx-v0.9.0`（本版不覆盖） |
| v0.9.1（已发布） | 无新 flag。`--server` 每次报文交换使用 context 剩余墙钟；比较与 `--repeat` 的后续轮次不再重新拿到库默认 2 秒读写上限。超时仍为 **124** | 已发布 `dnsx-v0.9.1`（本版不覆盖） |
| v0.10（已发布） | 唯一位置参数 `-`：stdin 逐行显式名字，串行复用 `Lookup`。每名独立超时。查询退出码 **124 > 1 > 4 > 0**。`--json` 每名一行紧凑 envelope。与显式 `--repeat` / `--compare-system` 互斥 | 已发布 `dnsx-v0.10.0`（本版不覆盖） |
| v0.10.1（已发布） | 无新 flag。进行中的 `--server` UDP/TCP 读在取消时只关闭本次连接并立刻返回 **130 / 143**，不再把剩余墙钟耗尽记成 **124**。stdout 断管走 `io_error` / **1**，不因 SIGPIPE 退出。`ParseName` 的内部空白与 `TrimSpace` 使用同一套 Unicode 空白 | 已发布 `dnsx-v0.10.1`（本版不覆盖） |
| v0.10.2（已发布） | 无新 flag，不新增查询。批处理读取、名字预校验，以及批量与 `--repeat` / `--compare-system` 互斥失败后的错误输出，纳入与查询输出相同的 SIGPIPE→EPIPE 保护，返回前恢复默认处置。Unix 上这次写出遇到已断开的 stdout 时退出 **1** / `io_error`，不再被 SIGPIPE 记成 141；不发 DNS。stdout 仍打开时，输入错误分类不变 | 已发布 `dnsx-v0.10.2`（本版不覆盖） |
| **v0.11.0（已发布）** | `--jobs <n>`：stdin 批量 opt-in 并发。十进制整数 **1–64**，默认 **1**。只有位置参数恰好是 `-` 时有效；单名字查询显式给出 → **2**（不查询）。非整数或越界 → **3**（不读 stdin、不查询）。最多 n 个名字同时 `Lookup`；`--timeout` 从该名字开始查询时计时。输出严格按输入顺序（只写已完成的连续前缀）。不传 `--jobs` 或 `--jobs 1` 时，输出字节与 v0.10.2 相同，仅版本号变为 `0.11.0` | 只用标准库 `sync` / `context`；不改 `go.mod`；附注标签 `dnsx-v0.11.0` |
| **v0.11.1（本版）** | 解析与全部参数预校验错误 JSON 的写失败统一为 **1 / io_error**；Unix 首次写前保护 SIGPIPE、返回前恢复。正常 stdout 的分类/优先级与人类仅 stderr 的错误码不变；不读 stdin、不发 DNS | 兼容修复，不新增 flag；两平台门禁见下文 |
| v0.11+（仅记录不实现） | TTL 百科与缓存转储、ANY、域名发现、网段扫描 | 见 §6 |

v0.9 兼容说明：不传 `--type SOA` 时查询通道、人类轨分组、JSON `records` / `server` / `system` / `match` / `cname` / `attempts` / `ttl` 与 v0.8 相同（当时 envelope `version` 为 `0.9.0`）。不传 `--type PTR` 时不自动做反向解析。不传 `--ttl` 时仍无 `ttl` 字段。不传 `--repeat` 时仍是单次查询。不传 `--server` 时仍走系统解析器。不传 `--type` 时仍是 A+AAAA。不传 `--cname` 时仍省略 `cname`。IP 字面量在默认 A/AAAA 通道**不**自动做 PTR。后续扩展**不得**把 dnsx 做成 dig。

v0.9.1 兼容说明（不新增 flag，当时 envelope `version` 为 `0.9.1`）：命令面与 JSON 字段形状与 v0.9.0 相同。`--server` 交换按本次剩余墙钟计时；超时仍为 **124**。不改 `go.mod`。

v0.10 兼容说明：位置参数不是 `-` 时，查询通道、人类轨、JSON 字段形状与 v0.9.1 相同，仅 envelope `version` 升为 `0.10.0`。`-` 才读 stdin。不传 `--repeat` / `--compare-system` / `--ttl` / `--cname` / `--type` / `--server` 时的单名字行为不变。批量不引入新的结果字段，每名仍是一个 `LookupReport`。不改 `go.mod`。

v0.10.1 兼容说明（不新增 flag，envelope `version` 为 `0.10.1`）：命令面与 JSON 字段形状与 v0.10.0 相同。取消进行中的报文读不再等到 `--timeout` 再返回 **124**；无信号时超时仍是 **124**，TCP 截断回退与剩余墙钟不变。stdout 写失败（含 Unix 断管）退出 **1** 且 stderr 说明 `io_error`。主机名内部出现 Unicode 空白（VT、FF、NBSP 等）为输入无效 **3**；首尾空白仍 trim。不做域名规范化。不改 `go.mod`。

v0.10.2 兼容说明（不新增 flag，envelope `version` 为 `0.10.2`）：命令面与 JSON 字段形状与 v0.10.1 相同。只补上批处理读取/预校验失败时错误输出的断管保护，不新增查询类型或 flag。stdout 正常时，全空或坏行仍是 **3**，读取 I/O 失败仍是 **1** / `io_error`，`--json` 失败对象 `result=null`。不改 `go.mod`。

v0.11.0 兼容说明：不传 `--jobs`，或显式 `--jobs 1`，批量仍逐名串行。人类轨、`-q` 与 `--json` JSONL 的字节与 v0.10.2 相同，仅 envelope `version` 与 `-V` 升为 `0.11.0`。`--jobs` 不引入新的结果字段，每名仍是一个 `LookupReport`。单名字查询显式给出 `--jobs` 是用法错误 **2**，不查询。`--jobs` 非整数或不在 1–64 是输入无效 **3**，不读 stdin、不查询。与显式 `--repeat` / `--compare-system` 的互斥规则不变，且仍先于读 stdin。不改 `go.mod`。

### v0.11.1 兼容修复：解析与参数错误的输出失败

本版不新增 flag。统一所有解析/参数预校验错误 JSON 的写失败：退出 **1**，stderr 含 `io_error`，不重试写出。覆盖未知 flag、缺 flag 值、缺少/多余位置参数、timeout/type/server/repeat/jobs、组合互斥与单名字预校验。Unix 在首次错误 JSON 写出前通过现有 `signal.Notify(SIGPIPE)` 保护，将断管转为 EPIPE，返回前 `signal.Stop` 恢复；若 SIGPIPE 原本已忽略，则不建立 Notify、不改变忽略状态。既有其他 Notify 订阅不移除。每条路径至多建立一次保护，不改全局配置或永久忽略信号。

stdout 正常时仍为原 **2 / 3**、原 `usage_error` / `invalid_input`、单个缩进 envelope 且 `result=null`；解析错误的原 stderr 文本保留。校验优先级按 §2.5 不变。参数前置错误零 stdin 读取、零 DNS；批量读取/坏行失败仍按既有读取规则且零 DNS。人类轨只写 stderr 的错误不因 stdout 已关闭而改码。

非目标：帮助/版本的写失败处理、DNS 算法、并发调度、取消语义、依赖和其他工具。目标平台 `win-x64` / `linux-x64`；macOS 未实跑不算本版验收。完成门禁为两平台全模块 `go test ./...` / `go vet ./...`，表驱动失败 writer 与正常 writer/人类轨控制，真实启动前断管、Unix SIGPIPE 恢复（默认、既有 ignore 与 Notify）、已有取消/保序回归，以及 `CGO_ENABLED=0 go build -trimpath -ldflags "-s -w"` 优化产物的 version/help/错误路径和 dnsx smoke（零 SKIP）。证据必须绑定实际提交与平台。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `LookupReport` |
| `-q, --quiet` | 只输出结果本身：查找模式 stdout 每行一个记录值（所求类型，不含 CNAME 链）；比较 / `--repeat` 模式 stdout 一行 `true` 或 `false`；抑制 stderr 详细信息；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出查找摘要（名字、查询族、超时预算；有 `--server` 时附带服务器地址）；`-vv` 追加错误原文 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `dnsx 0.11.1` |

**不提供 `--dry-run`**：dnsx 默认不修改系统状态，查找是只读 DNS 查询；`--dry-run` 无意义、不实现。

### 2.2 工具选项

| 选项 | 短 | 类型 | 默认 | 说明 |
|------|-----|------|------|------|
| `--timeout <duration>` | `-t` | duration | `5s` | 单次查找墙钟。比较模式覆盖两侧；`--repeat` 覆盖全部 n 次。stdin 批量时**每个名字各自一份**，不共享总预算。必须 `> 0`；`0` 或负值 → 退出码 **2**。非法格式 → 退出码 **3** |
| `--type <rr>` | | string | `A,AAAA` | 查询类型。大小写不敏感。允许：`A`、`AAAA`、`A,AAAA`（顺序无关、去重）；或单独的 `MX`、`TXT`、`NS`、`CNAME`、`PTR`、`SOA`。A/AAAA 不可与 MX/TXT/NS/CNAME/PTR/SOA 组合；MX/TXT/NS/CNAME/PTR/SOA 彼此不可组合。其它类型（含 ANY）或非法组合 → 退出码 **3**。对系统通道与 `--server` 通道同样生效 |
| `--server <host-or-ip>` | | string | 缺省 | 指定 DNS 服务器。省略则走系统解析器（与 v0.2 兼容）。`host-or-ip` 为 IPv4 / IPv6 / 主机名；**默认端口 53**。允许 `host:port` 与 `[IPv6]:port`（测试桩与非 53 服务）；纯 IPv6 字面量写成 `::1` 或 `[::1]`。非法值 → 退出码 **3**，**不发起**查找 |
| `--compare-system` | | bool | 关 | 比较系统解析器与 `--server` 所求类型的 RDATA 集合。**必须**同时给出 `--server`；否则用法错误（退出码 **2**），**不发起**查找。缺省不加，与 v0.3 兼容。不比较 CNAME 链、不比较 TTL。**不得**与 `--repeat` 同用（退出码 **2**） |
| `--cname` | | bool | 关 | 查询 A/AAAA（含默认 A+AAAA）且走 `--server` 时，从 Answer 按出现顺序抽出 CNAME 目标，写入 JSON `cname[]` 与人类轨 `CNAME:` 分组。`records` 仍只含所求类型。缺省关，与 v0.4 兼容。**不要求** `--server`：无 `--server` 或查询类型不是 A/AAAA 时忽略（不报错、省略 `cname`、人类轨不增行）。可与 `--repeat` 组合：链来自第一次查询 |
| `--repeat <n>` | | int | 缺省 | 对同一查询连续做 n 次，比较各次所求类型 RDATA 集合。**n 必须是整数且 ≥ 2**；`1`、`0`、负数、非整数、空串 → 退出码 **3**，**不发起**查找。缺省不加，与 v0.5 单次查询兼容。可与 `--server` / `--type` / `--cname` / `--ttl` 组合。**不得**与 `--compare-system` 同用（退出码 **2**）。比较仍只看 RDATA，不看 TTL |
| `--ttl` | | bool | 关 | 把 `--server` 通道 Answer 里每条所求类型 RR 的 TTL（秒）写入 JSON `records[].ttl` 与人类轨 `ttl=<n>`。**必须**同时给出 `--server`；否则用法错误（退出码 **2**），**不发起**查找、**不编造** TTL。缺省不加，与 v0.6 无 `ttl` 字段兼容。可与 `--type` / `--cname` / `--compare-system` / `--repeat` 组合。比较 / `--repeat` 的 `match` **不**纳入 TTL。`cname[]` 链目标不附 TTL |
| `--jobs <n>` | | int | `1` | 仅 stdin 批量：最多 n 个名字同时查询。**n 必须是十进制整数且在 1–64**。未给出等价于 1，输出与串行相同。`0`、大于 64、负数、非整数、空串 → 退出码 **3**，**不读 stdin、不查询**。单名字查询时显式给出（即使值合法）→ 退出码 **2**，**不查询**。不对同名去重 |

Duration 格式与 waitx / retryx / portcheck 相同：Go `time.ParseDuration`（`500ms`、`2s`、`1m30s`）。

查找超时占用 **124**（本次操作撞墙钟），与 portcheck「拨号超时仍为不通（1）」区分：dnsx 的产物是名字解释，超时不是「名字不存在」。

`--server` 非法（退出码 **3**）包括：空串、仅空白、含空白、带 `://` 的 URL、含路径分隔符、端口非 1–65535、无法解析的 IPv6 括号写法。未知 flag 或缺 `--server` / `--repeat` 的值仍是用法错误（**2**）。无 `--server` 却传 `--compare-system` 或 `--ttl` 也是用法错误（**2**）。`--repeat` 与 `--compare-system` 同用是用法错误（**2**）。无 `--server` 却传 `--cname` **不是**用法错误。`--repeat` 非法（退出码 **3**）包括：空串、仅空白、非整数、小于 2 的整数（含 0、1、负数）。stdin 批量与显式 `--repeat` 或 `--compare-system` 同用是用法错误（**2**），且发生在读取 stdin 之前。`--jobs` 的值先于这条互斥校验：非法 `--jobs` 已是 **3**。合法 `--jobs` 出现在单名字查询上是 **2**，也不读 stdin。`--cname` / `--ttl`（已有 `--server`）/ `--type` / `--server` / `--timeout` / `--jobs` 可与批量同用。

### 2.3 解析规则

- 满足（成功，非比较）：当前通道返回至少一条所求类型的记录。
- **缺省（无 `--server`）**：一次 `LookupIP(ctx, "ip", name)`，再按 `To4()` 分成 A / AAAA；仅 `--type A` 用 `ip4`，仅 `--type AAAA` 用 `ip6`。`--type MX` → `Resolver.LookupMX`；`--type TXT` → `LookupTXT`；`--type NS` → `LookupNS`；`--type CNAME` → `LookupCNAME`；`--type PTR` → `LookupAddr`（可注入）；`--type SOA` → 可注入 `LookupSOAFunc`（默认向 OS nameserver 发 TypeSOA，**不**走 `net.Resolver`，因标准库无 LookupSOA）。A–PTR 均走 `net.DefaultResolver`（可注入），**不**自己拼 DNS 报文。系统 `LookupCNAME` 返回最终规范名（多跳被折叠）；若规范名与查询名等价（忽略大小写与尾点）视为无 CNAME（NODATA，退出码 **1**）。`--type PTR`：若 `<name>` 是 IPv4/IPv6 字面量，写成对应 `in-addr.arpa` / `ip6.arpa` 后再查；若已是 `*.in-addr.arpa` / `*.ip6.arpa`（忽略大小写与尾点），原样作为 QNAME；系统通道把 arpa 名还原为 IP 再 `LookupAddr`。`--type SOA` 查询名原样作为 QNAME（不去掉尾点）。JSON `result.name` 仍是用户给出的名字。
- **`--server`（无 `--compare-system`）**：对规范化后的 `host:port`（缺省端口 53）发查询。UDP 优先；应答 TC 截断则改 TCP 一次。用 `miekg/dns` 构造最小查询（RD=1）。默认 A+AAAA 时分两次查询（先 A 后 AAAA）；A 若 NXDOMAIN 则不再查 AAAA，整次为 NXDOMAIN。Answer 里只收所求类型进 `records`。未开 `--cname` 时不展示链。`--type CNAME` 只查询 TypeCNAME，Answer 里只收 CNAME RR，**不**把同报文里的 A/AAAA 写入 `records`。`--type PTR` 只查询 TypePTR：IP 字面量先写成 arpa 名，已是 arpa 名则原样作为 QNAME；Answer 里只收 PTR RR。`--type SOA` 只查询 TypeSOA，Answer 里只收 SOA RR。未开 `--ttl` 时 `records[]` **不**含 `ttl`。
- **`--cname`（A/AAAA + `--server`）**：从该次 A（及随后 AAAA）查询的 Answer 按 RR 出现顺序抽出 CNAME 目标（保留报文里的尾点）。默认 A+AAAA 时两份 Answer 按首次出现去重后合并。目标重复（环路）即停；最多 16 跳。抽出的链写入 JSON `cname`（可空数组）与人类轨 `CNAME:` 分组；**不**改变 `records`、不改变退出码（有所求类型记录仍为 0，NODATA 仍为 1）。无链时人类轨不打 `CNAME:` 分组，JSON 仍为 `"cname": []`。
- **`--compare-system`（必须有 `--server`）**：同一 `name`、同一 `--type`，同一 `--timeout` 墙钟覆盖两侧。先走系统通道，再走 `--server` 报文通道。比较所求类型的 `(type, value)` **集合**（去重；与展示用的稳定排序无关；**不含** CNAME 链、**不含** TTL）。集合相同 → 退出码 **0**；不同 → **1**（检查类）。NXDOMAIN / NODATA 视为该侧空集合，仍比较（比较模式**不**因单侧 NXDOMAIN 返回 4）。任一侧超时 → **124**。SERVFAIL / 网络错误 → 退出码 **1** 且 `match=false`（`lookup_failed`）。同时开 `--cname` 时仅 server 侧可附 `cname[]`；`match` 仍只看所求类型。同时开 `--ttl` 时仅 server 侧 `records[]` 填 `ttl`；系统侧 `system[]` **不**填 `ttl`（不编造）。**不得**与 `--repeat` 同用。
- **`--repeat <n>`（n≥2）**：同一 `name`、同一 `--type`、同一通道（系统或 `--server`），同一 `--timeout` 墙钟覆盖全部 n 次，连续做 n 次查询。比较各次所求类型的 `(type, value)` **集合**（去重；与展示排序无关；**不含** CNAME 链、**不含** TTL）。全部相同 → 退出码 **0**；有次不同 → **1**（检查类）。NXDOMAIN / NODATA 视为该次空集合，仍比较（重复模式**不**因每次都是 NXDOMAIN 返回 4）。任一次超时 → **124**。任一次 SERVFAIL / 网络错误 → 退出码 **1** 且 `match=false`（`lookup_failed`）。`records` 为第一次查询的所求类型记录。同时开 `--cname` 时链来自第一次查询。同时开 `--ttl` 且走 `--server` 时，顶层 `records[]` 与 `attempts[].records[]` 均填 `ttl`。JSON 始终含 `attempts[]`（长度 n）与 `match`。缺省不加 `--repeat` 时不出现这两字段。
- **`--ttl`（必须有 `--server`）**：从 `--server` Answer 里所求类型 RR 的报文 TTL 字段取值（无符号秒，含 `0`）。写入 JSON `records[].ttl`（`--repeat` 时亦写入各次 `attempts[].records[].ttl`）。人类轨默认在记录 value 旁打印 `ttl=<n>`；`-q` 仍每行一个记录值（不含 `ttl=`，对齐 `--cname` 链不进 `-q`）。TTL 为 `0` 时 JSON 仍输出 `"ttl": 0`（不得因 omitempty 丢掉）。不解释缓存命中、剩余寿命或负缓存。无 `--server` 却传 `--ttl` → 退出码 **2**，**不发起**查找。
- 记录稳定排序：A 先于 AAAA，同类型按值升序；MX 按 preference 升序再按 host 升序；TXT / NS / PTR / SOA 按值升序。CNAME 记录（`--type CNAME`）与链目标保持 Answer 出现顺序，不按字典序重排。
- MX 的 `value` 为 `"<preference> <host>"`（preference 十进制、host 为通道返回的名字，不去掉尾点、不跟 CNAME）。
- CNAME 的 `value`（`--type CNAME` 的 `records[].value`，以及 `--cname` 的 `cname[]` 元素）为通道返回的目标名，不去掉尾点。
- PTR 的 `value` 为通道返回的目标域名，不去掉尾点。
- SOA 的 `value` 为 `"<mname> <rname> <serial> <refresh> <retry> <expire> <minimum>"`（名字不去掉尾点；整数十进制）。JSON 另含同名权威字段；`serial` / `refresh` / `retry` / `expire` / `minimum` 为 `0` 时仍输出。人类轨 `SOA:` 分组下一行即该 `value`（开 `--ttl` 时旁附 `ttl=<n>`）。`-q` 只打 `value`。
- 未开 `--ttl` 时 JSON **不包含** `ttl`（与 v0.6 兼容）。系统通道永远不填 `ttl`。
- 非比较、非重复模式：NXDOMAIN（系统通道：`net.DNSError.IsNotFound`；`--server`：RCODE NXDOMAIN）→ 退出码 **4**，不发起「重试到成功」。
- 非比较、非重复模式：名字存在但所求类型无记录（空切片且无 error，或等价 NODATA / NOERROR 空 Answer）→ 退出码 **1**。
- SERVFAIL、网络错误等 → 退出码 **1**（`lookup_failed`）。
- 非法主机名（空、trim 后为空、内部含空白、带 `://` 的 URL）→ 退出码 **3**，**不发起**查找。空白与 `strings.TrimSpace` 相同，按 Unicode 空白（`unicode.IsSpace`，含 VT U+000B、FF U+000C、NBSP U+00A0）。先 trim 首尾，再拒绝内部空白。不大小写折叠、不剥尾点、不做 IDNA。
- 非法 `--server` → 退出码 **3**，**不发起**查找。
- 不支持 Unix socket DNS、mDNS 专用通道（系统解析器若走 mDNS 则随 OS）。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。契约是命令行、输出结构与退出码。`localhost` 的 A/AAAA 是确定的本机夹具。`.invalid`、`.test`、MX、CNAME、PTR、SOA 的命令级结果用注入或 `127.0.0.1` 桩锁死，不访问系统解析器，也不因解析结果异常而 Skip。比较的系统侧用注入，或与确定的 `localhost` 场景对照。不改系统 DNS / hosts。

`--server` 成功路径**必须**由测试自建或注入 DNS 应答（随机高位端口），禁止依赖本机 `:53` 或公网。`--help` 示例 6 展示默认端口 53 的命令形；对应测试覆盖：help 含该字符串、非法 `--server` 退出 3、桩上 `--server 127.0.0.1:<port>` 锁死成功 / NXDOMAIN / 超时。

`--compare-system` 成功/失败路径同样禁止公网：系统通道注入 Lookup，`--server` 走自建桩。示例 8 展示命令形；对应测试覆盖：help 含该字符串、注入+桩集合相同退出 0 / 不同退出 1、`--type` 对两通道同样生效。示例 9：无 `--server` 却传 `--compare-system` 退出 2。

`--cname` 成功路径必须自建含 CNAME 的 DNS 桩。示例 10 展示命令形；对应测试覆盖：help 含该字符串、桩上 `--cname` 锁死链顺序与 `records` 仍为 A、未开 flag 时 JSON 省略 `cname`。示例 11：`--type CNAME`；注入锁死有记录时退出码 **0**；桩锁死只返回 CNAME、不含 A。

`--repeat` 成功/失败路径禁止公网：测试用自建桩或注入 Lookup。示例 12 展示 `--repeat 2` 命令形（smoke 也只用 n=2，不得打太多次）；对应测试覆盖：help 含该字符串、桩上两次相同退出 0 且 JSON 含 `attempts` 长度 2 与 `match=true`、按次变化的桩两次不同退出 1 且 `match=false`。示例 13：`--repeat 1` 退出 3。

`--ttl` 成功路径必须自建返回**已知 TTL** 的 DNS 桩。示例 14 展示命令形；对应测试覆盖：help 含该字符串、桩上 `--ttl` 锁死 `records[].ttl` 与人类轨 `ttl=<n>`、未开 flag 时 JSON 省略 `ttl`。示例 15：无 `--server` 却传 `--ttl` 退出 2。

`--type PTR` 成功路径必须自建返回已知 PTR 目标的 DNS 桩。示例 16 展示 `127.0.0.1 --type PTR` 命令形；对应测试覆盖：help 含该字符串、注入锁死有记录时退出码 **0**、桩上 IP 字面量与已是 arpa 的名字锁死 `records[].value` 为 PTR 目标。默认 A/AAAA 对 IP 字面量不自动 PTR，由注入锁死。

`--type SOA` 成功路径必须自建返回**已知 SOA 字段**的 DNS 桩。示例 17 展示 `--type SOA localhost` 命令形；对应测试覆盖：help 含该字符串、注入锁死有记录时退出码 **0**、桩上锁死 `mname` / `rname` / `serial` / `refresh` / `retry` / `expire` / `minimum` 与同源 `value` 一行。SOA 与 A/MX 等组合退出 3。不把公网当门禁。

stdin 批量成功/失败路径禁止公网：注入系统解析器或 `localhost` DNS 桩。示例 18 展示 `dnsx --type A -`；对应测试覆盖：help 含该字符串、注入 stdin 锁死保序与名字分块、`--json` 为每名一行紧凑 envelope。示例 19：`dnsx --repeat 2 -` 退出 2，且不读 stdin。`--compare-system` 与 `-` 同用同样退出 2（帮助文本写明，测试锁死）。坏末行、全空、读取错误均零查询。

`--jobs` 成功路径禁止公网：注入 `Lookup` 控制每个名字的延迟与完成顺序，或在 `localhost` 桩上人为延迟。示例 20 展示 `dnsx --jobs 4 --type A -`；对应测试覆盖：help 含该字符串、同时在查的数量不超过 n 且 n≥2 时确实重叠、倒序完成仍按输入顺序输出、重复名字都保留、`--jobs 1` 与不传时人类轨 / `-q` / JSONL 字节相同。单名字上的 `--jobs`、`--jobs 0`、`--jobs 65`、`--jobs abc` 分别为 **2 / 3 / 3 / 3**，且都不读 stdin。

示例 1 — 默认解析 localhost（A 和/或 AAAA）：

```bash
dnsx localhost
# → stdout: 按类型分组的地址，末行 elapsed: <ms>
# → 退出码: 0
```

示例 2 — JSON 机器轨：

```bash
dnsx --json localhost
# → stdout: 单个 JSON envelope，ok=true，result.records 非空
# → 退出码: 0
```

示例 3 — 仅查询 A：

```bash
dnsx --type A localhost
# → stdout: 仅 A 分组（本机无 A 时退出码 1）
# → 退出码: 0（本机 localhost 有 A 时）
```

示例 4 — NXDOMAIN：

```bash
dnsx no-such-host.invalid
# → 退出码: 4
```

示例 5 — 仅查询 MX（v0.2）：

```bash
dnsx --type MX localhost
# → stdout: MX 分组或仅 elapsed（无记录时）
# → 退出码: 0 / 1 / 4（本机可重复；不把公网当门禁）
```

示例 6 — 指定服务器（v0.3；默认端口 53）：

```bash
dnsx --server 127.0.0.1 localhost
# → 对该服务器:53 查询；本机无 DNS 服务时退出码 1 或 124，不作为门禁
# → 测试桩锁死：--server 127.0.0.1:<port> 对夹具名退出码 0
```

示例 7 — 非法 --server：

```bash
dnsx --server "bad server" localhost
# → 退出码: 3
```

示例 8 — 比较系统解析器与指定服务器（v0.4）：

```bash
dnsx --server 127.0.0.1 --compare-system localhost
# → 必须同时有 --server；本机 :53 无服务时退出码 1 或 124，不作为门禁
# → 测试：注入系统 Lookup + 自建桩锁死 match=true 退出 0、match=false 退出 1
```

示例 9 — 无 --server 却比较：

```bash
dnsx --compare-system localhost
# → 退出码: 2
```

示例 10 — 展示 CNAME 链（v0.5；缺省关）：

```bash
dnsx --server 127.0.0.1 --cname localhost
# → 对该服务器:53 查询 A+AAAA 并列出 Answer 中的 CNAME 链；本机无 DNS 服务时退出码 1 或 124，不作为门禁
# → 测试桩锁死：--server 127.0.0.1:<port> --cname --type A alias.dnsx-stub.test 退出码 0，cname 非空，records 仍为 A
```

示例 11 — 仅查询 CNAME（v0.5）：

```bash
dnsx --type CNAME localhost
# → stdout: CNAME 分组或仅 elapsed（无记录时）
# → 退出码: 0 / 1 / 4（本机可重复；不把公网当门禁）
# → 测试桩锁死：--type CNAME --server 对 alias.dnsx-stub.test 只返回 CNAME，不含 A
```

示例 12 — 连续查询并比较 RDATA（v0.6；缺省不加）：

```bash
dnsx --server 127.0.0.1 --repeat 2 localhost
# → 对该服务器:53 连续查 2 次并比较所求类型 RDATA；本机无 DNS 服务时退出码 1 或 124，不作为门禁
# → 测试桩锁死：--server 127.0.0.1:<port> --repeat 2 --type A dnsx-stub.test 退出码 0，attempts 长度 2，match=true
```

示例 13 — 非法 --repeat：

```bash
dnsx --repeat 1 localhost
# → 退出码: 3
```

示例 14 — 记录 RR 的 TTL 秒（v0.7；缺省不加）：

```bash
dnsx --server 127.0.0.1 --ttl localhost
# → 对该服务器:53 查询并在所求类型记录旁给出 TTL 秒；本机无 DNS 服务时退出码 1 或 124，不作为门禁
# → 测试桩锁死：--server 127.0.0.1:<port> --ttl --type A dnsx-stub.test 退出码 0，records[].ttl 为桩上已知秒数
```

示例 15 — 无 --server 却要 TTL：

```bash
dnsx --ttl localhost
# → 退出码: 2
```

示例 16 — 反向解析 PTR（v0.8）：

```bash
dnsx --type PTR 127.0.0.1
# → stdout: PTR 分组或仅 elapsed（无记录时）
# → 退出码: 0 / 1 / 4（本机可重复；不把公网当门禁）
# → 测试桩锁死：--type PTR --server 对 127.0.0.1（写成 1.0.0.127.in-addr.arpa）只返回 PTR 目标，JSON records[].value 为域名
```

示例 17 — 查询 SOA（v0.9）：

```bash
dnsx --type SOA localhost
# → stdout: SOA 分组（一行权威 RDATA）或仅 elapsed（无记录时）
# → 退出码: 0 / 1 / 4（本机可重复；不把公网当门禁）
# → 测试桩锁死：--type SOA --server 对 dnsx-stub.test 返回已知 mname/rname/serial/refresh/retry/expire/minimum
```

示例 18 — stdin 逐行批量（v0.10）：

```bash
dnsx --type A -
# → stdin 每行一个名字，串行查询；人类轨按名字分块
# → 测试注入锁死保序与重复；不把公网当门禁
# → --json 时每名一行紧凑 envelope，无批包装、无末尾汇总
```

示例 19 — 批量与 --repeat 互斥：

```bash
dnsx --repeat 2 -
# → 退出码: 2
# → 不读 stdin、不查询。显式 --compare-system 与 - 同用同样是 2
```

示例 20 — stdin 批量有界并发（v0.11；缺省 1，即串行）：

```bash
dnsx --jobs 4 --type A -
# → 最多 4 个名字同时查询；stdout 仍按输入顺序
# → 测试注入或 localhost 桩锁死，不把公网当门禁
# → 不传 --jobs 或 --jobs 1 时与串行字节相同（仅版本号不同）
```

### 2.5 stdin 批处理（v0.10 起；v0.11 可选 `--jobs`）

唯一位置参数**字节级恰好**是 `-` 时，从 stdin 逐行读取显式主机名并查询。未传 `--jobs` 或 `--jobs 1` 时**串行**，输出字节与 v0.10.2 相同，只是当前版本号为 `0.11.1`。v0.1–v0.9.1 不读 stdin。`" - "` 这种 trim 之后才像 `-` 的参数不是批量开关，仍走单名字 `ParseName`。

校验顺序（前者失败则不进入后者，不查询）：

1. flag 解析（未知 flag、缺值、多余位置参数 → **2**）。
2. `--timeout`（≤ 0 → **2**；非法 duration → **3**）、`--type`（非法 → **3**）。
3. 既有组合：无 `--server` 的 `--compare-system` / `--ttl` → **2**；`--repeat` 与 `--compare-system` 同用 → **2**；非法 `--repeat` → **3**；非法 `--server` → **3**。
4. `--jobs`：未给出则按 1。显式给出时必须是十进制整数 **1–64**（允许 `strconv.Atoi` 接受的形式，如 `04`）；空串、非整数或越界（含 `0`、`65`、负数）→ **3**，**不读 stdin、不查询**。值已合法但位置参数不是 `-` → **2**，**不查询**。本步在读取 stdin 之前，也在下一步批量互斥之前。
5. 若位置参数是 `-`：显式 `--repeat`（flag 出现且值已合法）或 `--compare-system` → **2**，**不读 stdin**。
6. 完整读取并校验**全部**名字。通过后才开始查询。

读取（生产入口 `os.Stdin`；测试注入 `io.Reader`）：

- LF 与 CRLF；最后一行可以没有换行。
- 只剥离输入开头的 UTF-8 BOM。
- 逐物理行（从 1 计数，含空行）`TrimSpace`，空行跳过。
- 保序，保留重复（同一名字出现两次就查两次）。
- 单行超过 1 MiB 视为读取失败。

名字规则：沿用 `ParseName`（同一套 Unicode 空白）。另拒绝非法 UTF-8、含 NUL、trim 后精确为 `-` 的行（不递归再读 stdin）。全空或任一坏行 → 退出码 **3**，`result=null`。坏行错误带**首个**坏行号。合法前缀不得提前查询。读取 I/O 失败 → 退出码 **1**，`error.code=io_error`，零查询。

查询：每个名字复用 `core.Lookup` 与同一个 `LookupReport` 模型。`--timeout` 每个名字独立，从**该名字真正开始查询**时计时，不从排队时算。系统解析器与 `--server` 两条通道都适用。不对同名去重：重复名字照样查两次。NODATA / NXDOMAIN / SERVFAIL / 超时后继续后面的名字。查询总退出码优先级 **124 > 1 > 4 > 0**（只聚合这四档）。

`--jobs n`（n≥2）最多 n 个名字同时在查。只用标准库 `sync` 与 `context` 限制并发、取消在途查询，不改 `go.mod`。n=1 走与 v0.10.2 相同的串行循环。

输出顺序严格按输入顺序。只有已完成的连续前缀才能写出（重排缓冲），不能按完成先后写。查询返回时上下文已取消，或该次退出码为中断，则这个名字不写入，它后面的名字也不再派发。人类分块、`-q`、`--json`（JSONL 每名一行）的形状与 v0.10 相同。`-v` 的 stderr 诊断以整行为单位加锁写出，不能交错半行。

SIGINT / SIGTERM：停止派发新名字，取消正在进行的查询，只写出已完成的连续前缀，然后退出 **130 / 143**。一次查询返回后若上下文已取消，不再派发后项。stdout 写失败（含启动前已断开的 stdout 管道）取消剩余查询，退出 **1**（`io_error`），不因 SIGPIPE 退出；已写出的前缀保留。Unix 上只在本次写出期间把 SIGPIPE 交给 `signal.Notify`，写失败成为 EPIPE，不用信号 141 结束进程，返回前 `signal.Stop` 恢复默认处置。读取失败、名字预校验失败，以及批量与显式 `--repeat` / `--compare-system` 互斥时的错误写出同样纳入这次保护。不重试写、不吞掉写错误。stdout 仍打开时，全空或坏行仍是 **3**（`--json` 为 `result=null`），读取 I/O 失败仍是 **1** / `io_error`。stdout 已断开且这次错误要写入 stdout 时退出 **1** / `io_error`；人类轨错误只写 stderr，没有写出 stdout 时不把输入错误改成输出失败。这些预校验失败都不发 DNS。非法 `--jobs` 与单名字上的 `--jobs` 同样不发 DNS。

可与批量同用：`--type`、`--timeout`、`--server`、`--cname`、已配套 `--server` 的 `--ttl`、`--jobs`、`-q` / `-v` / `--json` / `--no-color`。每名选项相同。

输出：

| 模式 | stdout |
|------|--------|
| 人类默认 | 按名字分块。块首行是该名字，其下与单名字人类轨相同（分组、`elapsed:`）。块之间空一行 |
| `-q` | 只输出记录值，每行一个。不含名字、`elapsed`、CNAME 链、`ttl=`。无记录的名字不占行 |
| `--json` | 每个名字一行紧凑完整 envelope（JSONL）。无数组包装，无末尾汇总。`--json` 优先于人类轨与 `-q` |
| 尚未查询的前置错误 | 只输出**一个**错误对象（与单名字错误相同的缩进 envelope），`result=null` |

单名字 `--json` 仍是单个缩进 envelope，不改成 JSONL。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 查找：至少一条所求类型记录。比较 / `--repeat`：各侧（各次）RDATA 集合相同。批量：每个名字都是 0 |
| 1 | 一般性失败 / 结果为否 | 查找：无记录（NODATA）或查找失败（SERVFAIL 等）。比较 / `--repeat`：集合不同，或任一侧（任一次）SERVFAIL / 网络错误。批量：任一名字为 1，且没有 124。stdin 读取失败或 stdout 写失败（`io_error`）也是 1，并立即停止 |
| 2 | 用法错误 | 未知 flag、缺参数、多余参数、`--timeout` ≤ 0、**无 `--server` 却传 `--compare-system`**、**无 `--server` 却传 `--ttl`**、**`--repeat` 与 `--compare-system` 同用**、**stdin 批量与显式 `--repeat` 或 `--compare-system` 同用**、**单名字查询却显式给出 `--jobs`** |
| 3 | 输入无效 | duration 无法解析、`--type` 非 A/AAAA/MX/TXT/NS/CNAME/PTR/SOA 或非法组合、主机名语法非法、**非法 `--server`**、**非法 `--repeat`**、**非法 `--jobs`（非整数，或不在 1–64）**、**stdin 全空或清单含坏行**（非法 UTF-8、NUL、精确 `-`、`ParseName` 拒绝） |
| 4 | 资源不存在 | NXDOMAIN（名字不存在）。比较 / `--repeat` 模式不因 NXDOMAIN 返回 4。批量：出现 4 且没有 1 或 124 时为 4 |
| 5 | 权限不足 | v0.10 **不占用** |
| 10–63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | 本次查找（比较时含任一侧；`--repeat` 含任一次；批量时任一名字）撞上 `--timeout` 墙钟 |

信号处理：收到 SIGINT/SIGTERM 时取消查找上下文。`--server` 的每次 UDP 或 TCP 交换只关闭**本次拥有的连接**，让正在进行的读立刻返回，退出 **130 / 143**（shell 惯例），不把剩余墙钟耗尽改记为 **124**。无信号时超时仍是 **124**。截断后的 TCP 回退仍使用 context 上的剩余墙钟。批量时停止派发新名字，取消正在进行的查询，只写出已完成的连续前缀，沿用该信号码，不改写成聚合码。查询返回时若上下文已取消，该名字不写入。stdout 断管不是信号退出：写失败为 **1** / `io_error`，并取消剩余查询。批量读取或预校验失败后的错误写出同样不是信号退出；保护在返回前结束，且不发 DNS。

批量查询聚合只在 0 / 1 / 4 / 124 之间取更严重者，优先级 **124 > 1 > 4 > 0**。中断与 `io_error` 不参与这组聚合：它们立即停止派发。前置用法/输入错误在查询之前返回，不聚合。

v0.11 实际可能出现的退出码：**0、1、2、3、4、124、130、143**。退出码 5 预留不出现。比较 / `--repeat` 模式实际可能出现 **0、1、2、3、124、130、143**（不因 NXDOMAIN 返回 4）。`--cname` / `--ttl` / `--type PTR` / `--type SOA` / stdin 批量 / `--jobs` 不新增 10–63 码（批量与 `--jobs` 占用用法错误 **2**、输入无效 **3**，以及 `io_error` 的 **1**）。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"dnsx"`。

成功（`dnsx --json localhost`，地址随本机 hosts 而变）。未开 `--cname`、未开 `--repeat`、未开 `--ttl` 时**省略** `cname` / `attempts` / `records[].ttl`（字段形状与 v0.11.0 相同，仅 `version` 升为 `0.11.1`）。`--jobs` 不增加字段。单名字仍是**一个缩进** envelope：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": true,
  "result": {
    "name": "localhost",
    "types": ["A", "AAAA"],
    "records": [
      {"type": "A", "value": "127.0.0.1"},
      {"type": "AAAA", "value": "::1"}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000
  },
  "error": null
}
```

`--server` 成功示意（自建桩；不把公网当门禁）。`server` 为规范化后的 `host:port`（缺省补 `:53`）；**无 `--server` 时省略该字段**：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": true,
  "result": {
    "name": "dnsx-stub.test",
    "types": ["A"],
    "records": [
      {"type": "A", "value": "192.0.2.1"}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000,
    "server": "127.0.0.1:5353"
  },
  "error": null
}
```

`--ttl` 成功示意（自建桩返回已知 TTL；不把公网当门禁）。开了 `--ttl` 时每条所求类型记录**始终**含 `ttl`（秒；`0` 仍输出）：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": true,
  "result": {
    "name": "dnsx-stub.test",
    "types": ["A"],
    "records": [
      {"type": "A", "value": "192.0.2.1", "ttl": 300}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000,
    "server": "127.0.0.1:5353"
  },
  "error": null
}
```

`--cname` 成功示意（自建桩；不把公网当门禁）。开了 `--cname` 且为 A/AAAA + `--server` 时 **始终出现** `cname`（无链则为 `[]`）：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": true,
  "result": {
    "name": "alias.dnsx-stub.test",
    "types": ["A"],
    "records": [
      {"type": "A", "value": "192.0.2.1"}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000,
    "server": "127.0.0.1:5353",
    "cname": ["dnsx-stub.test."]
  },
  "error": null
}
```

MX 成功示意（注入夹具；不把公网当门禁）：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": true,
  "result": {
    "name": "localhost",
    "types": ["MX"],
    "records": [
      {"type": "MX", "value": "10 mail.localhost"}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000
  },
  "error": null
}
```

`--type CNAME` 成功示意（自建桩）。链写在 `records`，**不**填 `cname[]`：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": true,
  "result": {
    "name": "alias.dnsx-stub.test",
    "types": ["CNAME"],
    "records": [
      {"type": "CNAME", "value": "dnsx-stub.test."}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000,
    "server": "127.0.0.1:5353"
  },
  "error": null
}
```

`--type PTR` 成功示意（自建桩；IP 字面量写成 arpa 再查；`name` 仍是用户给出的字面量）：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": true,
  "result": {
    "name": "127.0.0.1",
    "types": ["PTR"],
    "records": [
      {"type": "PTR", "value": "localhost."}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000,
    "server": "127.0.0.1:5353"
  },
  "error": null
}
```

`--type SOA` 成功示意（自建桩；权威字段与 `value` 同源）：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": true,
  "result": {
    "name": "dnsx-stub.test",
    "types": ["SOA"],
    "records": [
      {
        "type": "SOA",
        "value": "ns.dnsx-stub.test. hostmaster.dnsx-stub.test. 2026010101 3600 600 86400 300",
        "mname": "ns.dnsx-stub.test.",
        "rname": "hostmaster.dnsx-stub.test.",
        "serial": 2026010101,
        "refresh": 3600,
        "retry": 600,
        "expire": 86400,
        "minimum": 300
      }
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000,
    "server": "127.0.0.1:5353"
  },
  "error": null
}
```

NXDOMAIN（`dnsx --json no-such-host.invalid`）：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": false,
  "result": {
    "name": "no-such-host.invalid",
    "types": ["A", "AAAA"],
    "records": [],
    "elapsed_ms": 12.0,
    "timeout_ms": 5000
  },
  "error": {
    "code": "not_found",
    "message": "no-such-host.invalid: NXDOMAIN"
  }
}
```

`--compare-system` 集合相同（注入系统 Lookup + 自建桩；不把公网当门禁）。为避开 v0.3 已发布的字符串字段 `server`（`host:port`），指定服务器通道的 RDATA 仍在 `records`；系统通道在 `system`；`match` 为 bool：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": true,
  "result": {
    "name": "dnsx-stub.test",
    "types": ["A"],
    "records": [
      {"type": "A", "value": "192.0.2.1"}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000,
    "server": "127.0.0.1:5353",
    "system": [
      {"type": "A", "value": "192.0.2.1"}
    ],
    "match": true
  },
  "error": null
}
```

`--compare-system` 集合不同（`ok=false` 且 `result` 仍给出两侧；`error.code="mismatch"`）：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": false,
  "result": {
    "name": "dnsx-stub.test",
    "types": ["A"],
    "records": [
      {"type": "A", "value": "192.0.2.1"}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000,
    "server": "127.0.0.1:5353",
    "system": [
      {"type": "A", "value": "127.0.0.1"}
    ],
    "match": false
  },
  "error": {
    "code": "mismatch",
    "message": "dnsx-stub.test: system and server RDATA differ"
  }
}
```

`--repeat` 全部相同（自建桩；不把公网当门禁）。`records` 为第一次查询；`attempts` 长度 n；`match` 为 bool。未开 `--repeat` 时**省略**这两字段：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": true,
  "result": {
    "name": "dnsx-stub.test",
    "types": ["A"],
    "records": [
      {"type": "A", "value": "192.0.2.1"}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000,
    "server": "127.0.0.1:5353",
    "attempts": [
      {"records": [{"type": "A", "value": "192.0.2.1"}]},
      {"records": [{"type": "A", "value": "192.0.2.1"}]}
    ],
    "match": true
  },
  "error": null
}
```

`--repeat` 有次不同（`ok=false` 且 `result` 仍给出各次；`error.code="mismatch"`）：

```json
{
  "tool": "dnsx",
  "version": "0.11.1",
  "command": "dnsx",
  "ok": false,
  "result": {
    "name": "dnsx-stub.test",
    "types": ["A"],
    "records": [
      {"type": "A", "value": "192.0.2.1"}
    ],
    "elapsed_ms": 1.2,
    "timeout_ms": 5000,
    "server": "127.0.0.1:5353",
    "attempts": [
      {"records": [{"type": "A", "value": "192.0.2.1"}]},
      {"records": [{"type": "A", "value": "192.0.2.99"}]}
    ],
    "match": false
  },
  "error": {
    "code": "mismatch",
    "message": "dnsx-stub.test: repeated RDATA differ"
  }
}
```

用法 / 输入错误：`result` 为 `null`，`error.code` 为 `usage_error` / `invalid_input`。批量前置错误同样只有这一个对象。

stdin 批量查询开始之后，`--json` 改为 JSONL：每个名字一行紧凑 envelope（`SetEscapeHTML(false)`，无缩进），例如两个名字：

```json
{"tool":"dnsx","version":"0.11.1","command":"dnsx","ok":true,"result":{"name":"one.test","types":["A"],"records":[{"type":"A","value":"192.0.2.1"}],"elapsed_ms":1.2,"timeout_ms":5000},"error":null}
{"tool":"dnsx","version":"0.11.1","command":"dnsx","ok":false,"result":{"name":"nx.test","types":["A"],"records":[],"elapsed_ms":1.2,"timeout_ms":5000},"error":{"code":"not_found","message":"nx.test: NXDOMAIN"}}
```

没有外包数组，没有末尾汇总对象。某一名字失败仍输出该名字的完整 envelope，然后继续下一个名字，直到中断或输出失败。

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `LookupReport`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `name` | string | 非空 | 用户给出的名字（trim 后） |
| `types` | string[] | 非空 | 实际查询的类型，稳定序 `A`、`AAAA`、`MX`、`TXT`、`NS`、`CNAME`、`PTR`、`SOA`（本版一次查询只出现 A+AAAA 或其中一种） |
| `records` | object[] | 非空数组（可空元素） | `{type, value}`，开 `--ttl` 时另有 `ttl`；`--type SOA` 另有权威字段；无记录时为 `[]`。查找模式：当前通道。比较模式：指定服务器通道。`--repeat`：第一次查询。**不含** `--cname` 抽出的链（链在 `cname`） |
| `records[].type` | string | 非空 | `A` / `AAAA` / `MX` / `TXT` / `NS` / `CNAME` / `PTR` / `SOA` |
| `records[].value` | string | 非空 | A/AAAA：IP 字面量（IPv6 不含方括号）；MX：`"<preference> <host>"`；TXT：TXT 文本；NS：NS host；CNAME：目标名；PTR：PTR 目标域名；SOA：`"<mname> <rname> <serial> <refresh> <retry> <expire> <minimum>"` |
| `records[].mname` | string | 仅 SOA | 主名字服务器。非 SOA 省略 |
| `records[].rname` | string | 仅 SOA | 管理员邮箱名（RNAME）。非 SOA 省略 |
| `records[].serial` | uint | 仅 SOA | 序列号。`0` 仍输出。非 SOA 省略 |
| `records[].refresh` | uint | 仅 SOA | 刷新间隔（秒）。`0` 仍输出。非 SOA 省略 |
| `records[].retry` | uint | 仅 SOA | 重试间隔（秒）。`0` 仍输出。非 SOA 省略 |
| `records[].expire` | uint | 仅 SOA | 过期间隔（秒）。`0` 仍输出。非 SOA 省略 |
| `records[].minimum` | uint | 仅 SOA | 最小 TTL（秒）。`0` 仍输出。非 SOA 省略 |
| `records[].ttl` | uint | 可省略 | 该 RR 的 TTL 秒。**仅 `--ttl` 且 `--server` 通道**出现（`--repeat` 时顶层与 `attempts[].records[]` 同样出现）。`0` 仍输出。未开 `--ttl` 则省略。系统通道 / `system[]` 永不出现 |
| `elapsed_ms` | float | 非空 | 本次查找墙钟（毫秒）；比较模式含两侧；`--repeat` 含全部 n 次 |
| `timeout_ms` | float | 非空 | 配置的查找超时 |
| `server` | string | 可省略 | 规范化后的查询目标 `host:port`。仅 `--server` 时出现（比较 / `--repeat` 有 `--server` 时也出现） |
| `system` | object[] | 仅比较模式 | 系统通道 `{type, value}` 数组（**无** `ttl`）。非比较模式省略 |
| `attempts` | object[] | 仅 `--repeat` | 长度 n；每项 `{records}`，形状同顶层 `records`。未开 `--repeat` 则省略 |
| `match` | bool | 比较或 `--repeat` | 比较：两侧所求类型 RDATA 集合是否相等。`--repeat`：各次集合是否全部相等。**不比较 TTL**。查找模式省略 |
| `cname` | string[] | 可省略 | CNAME 目标按 Answer 顺序。**未开 `--cname` 则省略**。开了且为 A/AAAA + `--server` 时始终出现（无链为 `[]`）。`--repeat` 时来自第一次查询。`--type CNAME` 不填此字段 |

未开 `--ttl` 时无 `ttl` 字段（v0.8 JSON 形状兼容，仅 `version` 变化）。无单独的 `preference` 字段（已编码进 MX 的 `value`）。非 SOA 记录不含 `mname` / `rname` / `serial` / `refresh` / `retry` / `expire` / `minimum`。非比较、非 `--repeat` 不出现 `system` / `attempts` / `match`。未开 `--cname` 不出现 `cname`。

### 4.3 错误码（error.code）

`not_found` · `no_records` · `lookup_failed` · `mismatch` · `timeout` · `usage_error` · `invalid_input` · `io_error`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `not_found` | 4 | NXDOMAIN（非比较、非 `--repeat`） |
| `no_records` | 1 | 名字可解析但所求类型无记录（非比较、非 `--repeat`） |
| `lookup_failed` | 1 | SERVFAIL、网络错误等（比较任一侧 / `--repeat` 任一次失败亦用此码，且 `match=false`） |
| `mismatch` | 1 | `--compare-system` 两侧或 `--repeat` 各次 RDATA 集合不同 |
| `timeout` | 124 | 查找撞上 `--timeout`（比较任一侧 / `--repeat` 任一次超时） |
| `usage_error` | 2 | flag / 参数个数 / `--timeout` ≤ 0 / 无 `--server` 却传 `--compare-system` / 无 `--server` 却传 `--ttl` / `--repeat` 与 `--compare-system` 同用 / **stdin 批量与显式 `--repeat` 或 `--compare-system` 同用** / **单名字查询显式给出 `--jobs`** |
| `invalid_input` | 3 | duration / `--type` / 主机名 / **`--server`** / **`--repeat`** / **`--jobs`** 无法解析；**stdin 全空或首个坏行**（含行号） |
| `io_error` | 1 | 读 stdin 失败（含单行超过 1 MiB）或 stdout 写失败（含单名字/批量结果及全部解析、参数预校验错误 JSON）。立即停止，不继续查询；stdout 无法写出时仅 stderr 诊断 |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 查找：可选 `CNAME:` 链分组 + 按所求类型分组列出记录值（开 `--ttl` 时在 value 旁 `ttl=<n>`），末行 `elapsed: <duration>`；比较：`system:` / `server:` 两侧分组（server 侧可先打 `CNAME:`；开 `--ttl` 时仅 server 侧记录带 `ttl=`）+ `match: true\|false` + `elapsed:`；`--repeat`：`attempt 1:` … `attempt n:` 分组 + `match: true\|false` + `elapsed:`；`-q` 时查找每行一个所求类型记录值（不含链、不含 `ttl=`）、比较 / `--repeat` 只打一行 `true`/`false` | `-v`/`-vv` 查找摘要；用法/输入错误 |
| `--json` | 单名字：单个缩进 envelope。批量：每名一行紧凑 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |

成功与「有解释结果的失败」（NXDOMAIN、比较不匹配等）人类轨仍在 **stdout** 写结果块，退出码表达语义。颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。

人类轨默认形态（示意）：

```
A:
  127.0.0.1
AAAA:
  ::1
elapsed: 1.2ms
```

`--cname` 示意（`--server` 桩；`records` 仍是 A）：

```
CNAME:
  hop.dnsx-stub.test.
  dnsx-stub.test.
A:
  192.0.2.1
elapsed: 1.2ms
```

`--ttl` 示意（`--server` 桩；未开则无 `ttl=`）：

```
A:
  192.0.2.1 ttl=300
elapsed: 1.2ms
```

`--type CNAME` 示意：

```
CNAME:
  dnsx-stub.test.
elapsed: 1.2ms
```

`--type PTR` 示意（桩；IP 字面量写成 arpa 再查）：

```
PTR:
  localhost.
elapsed: 1.2ms
```

`--type SOA` 示意（桩；一行权威 RDATA）：

```
SOA:
  ns.dnsx-stub.test. hostmaster.dnsx-stub.test. 2026010101 3600 600 86400 300
elapsed: 1.2ms
```

MX 示意：

```
MX:
  10 mail.localhost
elapsed: 1.2ms
```

比较模式示意（`--compare-system`，人类轨标签 `system:` / `server:` 对应 JSON `system` / `records`）：

```
system:
  A:
    127.0.0.1
server:
  A:
    192.0.2.1
match: false
elapsed: 1.2ms
```

`--repeat` 示意（桩上两次相同）：

```
attempt 1:
  A:
    192.0.2.1
attempt 2:
  A:
    192.0.2.1
match: true
elapsed: 1.2ms
```

无某类型记录时省略该分组。比较模式某侧无记录时仍输出该侧标题，其下无分组。`--repeat` 某次无记录时仍输出该次标题。`-q` 不输出 `elapsed` 行，也不输出 CNAME 链与 `ttl=`；比较 / `--repeat` 的 `-q` 只打 `true`/`false`。查找模式人类轨 stdout **不**另打 `server` 行（避免破坏 `-q` 管道）；服务器出现在 JSON `result.server` 与 `-v` stderr。

stdin 批量人类轨在每个单名字块前加一行名字，块之间空一行。`-q` 仍只拼记录值。示意（两个名字，第二个 NXDOMAIN）：

```
localhost
A:
  127.0.0.1
elapsed: 1.2ms

no-such-host.invalid
elapsed: 12ms
```

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 主机名 / IDN / IPv4 / IPv6 字面量：无 `--server` 时按操作系统解析器（Windows 与 Unix 的 A–PTR 走 Go `net.DefaultResolver`，可注入；SOA 走可注入 `LookupSOAFunc`，默认向 OS nameserver 发 TypeSOA）；有 `--server` 时把该名字放进 DNS 问句，由目标服务器作答。比较模式系统侧同样走可注入的系统解析器。
- 换行：命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。stdin 批量接受 LF 与 CRLF，允许无末换行，只剥开头 UTF-8 BOM。
- 跨平台显式用例：`localhost` A/AAAA（至少一条环回记录）、`--type A`、`--type MX`（注入或 `127.0.0.1` 桩锁死）、`--type CNAME`（注入或桩锁死）、`--type PTR 127.0.0.1`（注入或桩锁死）、`--type SOA localhost`（注入或桩锁死）、RFC 2606 `.invalid` NXDOMAIN（注入锁死，不访问系统解析器）、UTF-8 主机名语法拒绝（含 Unicode 空白：VT / FF / NBSP）、**非法 `--server` 退出 3**、**自建桩 `--server` 成功 / NXDOMAIN / 超时**、**无 `--server` 却 `--compare-system` 退出 2**、**注入+桩 `--compare-system` 相同 0 / 不同 1**（系统侧为注入或确定的 localhost）、**自建含 CNAME 的桩 `--cname` 锁死链与 records 类型**、**非法 `--repeat 1` 退出 3**、**桩上 `--repeat 2` 相同 0 / 按次变化不同 1**、**`--repeat` 与 `--compare-system` 同用退出 2**、**无 `--server` 却 `--ttl` 退出 2**、**桩上 `--ttl` 锁死已知 TTL 秒**、**桩上 `--type PTR` 锁死 PTR 目标（IP 字面量与已是 arpa 的名字）**、**默认 A/AAAA 对 IP 字面量不自动 PTR**、**桩上 `--type SOA` 锁死权威字段**、**`--type A,SOA` 退出 3**。不得用公网替代，也不因系统解析器结果异常而 Skip。
- 时钟与 DNS 均为 I/O：系统通道单测可注入 `LookupFunc` / `LookupMXFunc` / `LookupTXTFunc` / `LookupNSFunc` / `LookupCNAMEFunc` / `LookupAddrFunc` / `LookupSOAFunc`；`--server` / `--cname` / `--compare-system` / `--repeat` / `--ttl` / `--type PTR` / `--type SOA` 通道测试必须自建或注入 DNS 应答（含 CNAME、按次变化的 repeat 夹具、**已知 TTL**、**PTR 反向夹具**与 **已知 SOA**），禁止公网门禁。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 ANY / SVCB / HTTPS。MX / TXT / NS 已在 **v0.2** 落地。`--server` 已在 **v0.3** 落地。`--compare-system` 已在 **v0.4** 落地。CNAME **类型**与 **opt-in 链展示**已在 **v0.5** 落地；不做默认展开链、不跟随 CNAME 去查下一跳 A（`--type CNAME` 停在 CNAME）。`--repeat` 已在 **v0.6** 落地。`--ttl`（记录上的 TTL 秒）已在 **v0.7** 落地。`--type PTR` 已在 **v0.8** 落地；不把默认 A/AAAA 通道上的 IP 字面量改成自动 PTR。`--type SOA` 已在 **v0.9** 落地；只解释权威记录字段，不跟 NS、不做区域传送。
- ❌ 不做区域传送（AXFR/IXFR）、DNSSEC 验证、`+trace`、EDNS 选项百科。
- ❌ 不做 `--watch`、扫描网段、域名发现或字典爆破。v0.10 的 `-` 只查询清单中的显式名字。v0.11 的 `--jobs` 只是这份显式清单的有界并发（1–64），不是扫描，也不发现域名。`--repeat` 只比较同一查询的 n 次 RDATA，不是负载发生器，且不能与 stdin 批量同用。
- ❌ 不做 TTL 百科、缓存转储、缓存命中/剩余寿命解释。本版只把 `--server` Answer 里所求类型 RR 的 TTL 秒写入 `records[].ttl`。比较 / `--repeat` 也不比较 TTL、不把 CNAME 链纳入 `match`。系统通道不编造 TTL。
- ❌ 不做配置文件、man 页、shell 补全（本版仅 `--help`）。stdin 批量已在 v0.10 落地，仅限唯一位置参数 `-`。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。
- ❌ 不把公网主机或真实互联网当测试门禁。
- ❌ 不改 portcheck。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx / waitx / portcheck 同一解析器；Cobra 对平坦工具过重 | N/A |
| `github.com/miekg/dns` | `--server` 最小 DNS 查询/应答报文（含 CNAME / PTR / SOA RR 与 RR TTL）；系统通道 SOA 默认亦用 TypeSOA | 已在 `go.mod` | 手写 RFC 1035；`net.Resolver`+自定义 Dial | 系统解析器无法指向任意服务器，也通常拿不到 TTL / SOA；v0.9 复用 TypeSOA，**不改 go.mod** | N/A |
| `golang.org/x/sys` | Windows 读取适配器 DNS 列表（系统通道 SOA） | 已在 `go.mod` | 手写 iphlpapi | 已有依赖；Unix 读 resolv.conf。**不改 go.mod** | N/A |
| `net` | 系统 DNS 解析（`LookupIP` / `LookupMX` / `LookupTXT` / `LookupNS` / `LookupCNAME` / `LookupAddr`） | 标准库 | — | 缺省通道 A–PTR 与比较模式系统侧调用系统解析 API；SOA 无对应 Lookup | N/A |
| `time` | duration 解析、墙钟 | 标准库 | — | 与 waitx / portcheck 同一 duration 方言 | N/A |
| `context` | 单次查找取消与超时；`--jobs` 停止派发并取消在途查询 | 标准库 | — | `WithTimeout` 在该名字开始 `Lookup` 时建立，不从排队时算 | N/A |
| `sync` | `--jobs` 的并发上限、重排缓冲与 stderr 整行互斥 | 标准库 | 第三方工作池 | 只用标准库，不改 `go.mod` | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 waitx / portcheck | N/A |

不引入 Cobra、pcap。不把 miekg/dns 抽到跨工具 `internal/`。本版**不改** `go.mod`。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.11.1 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 不新增依赖；并发只用标准库 `sync` / `context` |
| `scripts/smoke.ps1` | 改 dnsx 段 | `--version` 与 JSON `version` 升为 `0.11.1`；增加参数错误分类控制；保留帮助、`--jobs` 桩与既有 smoke。不改其他工具段 |
| `.github/workflows/release-go.yml` | 不改 | 标签白名单已覆盖 `dnsx-v*` |
| `README.md` | 改 dnsx 行 | 工具状态表 dnsx 行升到 v0.11.1 |
| `docs/conventions.md` | 不改 | §5 已列举 `cmd/dnsx` |
| `xutils-go/internal/*` 共享提取 | 不提取 | 批量逻辑留在 `internal/dnsx` |

不改 waitx / retryx / sizex / portcheck 行为与 golden。

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。复用 `release-go.yml`（`dnsx-v*` 已接入，本版不改 workflow）。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/dnsx.exe ./cmd/dnsx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/dnsx     ./cmd/dnsx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/dnsx     ./cmd/dnsx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `dnsx.exe` |
| `linux-x64` / `osx-arm64` | `dnsx` |

- 版本 `0.11.1`，独立附注标签 `dnsx-v0.11.1`。不覆盖 `dnsx-v0.11.0`。
- `-V/--version` 输出 `dnsx 0.11.1`。
- 项目位置：`xutils-go/cmd/dnsx/` + `xutils-go/internal/dnsx/{cli,core,output}`；测试桩 `internal/dnsx/dnstest`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 portcheck：`cli` 装配 pflag / 颜色 / 调度；`core` 解析名字、`--server`、比较、`--repeat`、`--ttl`、CNAME 链抽取、PTR 反向名转换与 SOA 查找（系统通道可注入 IP / MX / TXT / NS / CNAME / Addr / SOA；`--server` 走报文）；`output` 只渲染 `LookupReport`。
- 核心解析、链抽取、arpa 转换、SOA 字段装配与集合比较纯函数化并单测；真实 `LookupIP` / `LookupCNAME` / `LookupAddr` / 默认 SOA nameserver 与本机 `localhost` 是 I/O；`--server` / `--cname` / `--compare-system` / `--repeat` / `--ttl` / `--type PTR` / `--type SOA` 必须自建或注入应答（TTL 用已知秒数；PTR 用已知目标；SOA 用已知字段）。禁止公网门禁。
- 命令级：`os/exec` 构建产物 + 进程内 `cli.Run`；人类轨与 `--json` 双覆盖。
- `--help` 二十条示例均有对应测试。
- stdin 批量：坏末行零查询、读取错误、组合优先级（超时 / 类型 / server / repeat 值先于 `--jobs`，`--jobs` 先于批量互斥，批量互斥先于读 stdin）、重复保序、每名独立超时、混合失败按 124>1>4>0 聚合、取消后不再查询、writer 失败后不再查询、`--ttl`+`--cname` 可与批量同用、单名字缩进 JSON 仍兼容。测试只注入系统解析器或 localhost DNS 桩。
- `--jobs`：注入 `Lookup` 证明同时在查不超过 n、n≥2 时重叠、倒序完成仍按输入顺序写出、重复名字都保留、`--jobs 1` 与省略时人类轨 / `-q` / JSONL 字节相同、每名超时从开始查询时独立计算并按 124>1>4>0 聚合、取消后只输出已完成前缀且不再派发、断管取消剩余查询、单名字 / `0` / `65` / `abc` 分别为 2/3/3/3 且都不读 stdin。另用带人为延迟的 localhost 桩断言 `--jobs` 总耗时明显小于串行（留余量，避免抖动）。`-v` 诊断整行加锁。
- 跨平台显式用例：`localhost` A/AAAA、`--type A`、`--type MX`（注入或桩）、`--type CNAME`（注入或桩）、`--type PTR 127.0.0.1`（注入或桩）、`--type SOA`（注入或桩）、`.invalid` NXDOMAIN（注入，不访问系统解析器）、UTF-8 非法名（含 Unicode 空白）、非法 `--server`、桩上 `--server`、无 `--server` 的 `--compare-system`、注入或 localhost 系统侧的比较相同/不同、桩上 `--cname` 链与 records 类型、非法 `--repeat`、桩上 `--repeat 2` 相同/不同、`--repeat` 与 `--compare-system` 互斥、无 `--server` 的 `--ttl`、桩上 `--ttl` 已知秒数、桩上 PTR 目标、默认 A/AAAA 对 IP 字面量不自动 PTR、桩上 SOA 权威字段、SOA 与其它类型组合退出 3。另有：取消打断本次 UDP/TCP 读（**130 / 143**，不等满超时）、无信号时桩超时仍 **124**、真实 Unix stdout 断管退出 **1** / `io_error` 且不查询第二项、stdin 坏末行（NBSP 等）在 stdout 正常时退出 **3**、`result=null`、零查询。v0.10.2 用受控子进程和真实匿名管道覆盖：空 stdin、NBSP 坏行、目录 fd 注入的读取错误、批量互斥预校验，以及有效批次。父端先关读端再释放写端，带期限，只清理自建进程。stdout 已断开且错误要写入 stdout 时退出 **1** 而不是信号 141，预校验失败时 stub 请求数为 0；stdout 仍打开时输入错误分类不变。读取 I/O 错误保持 `io_error`。
