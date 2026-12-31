# waitx — 等到条件成立

> 状态：v0.12.1 PID 范围与进程退出判定 · 技术栈：Go · 版本目标：0.12.1

## v0.12.1 PID 范围与进程退出判定

当脚本用 `waitx --once pid <PID>` 决定能否启动下一步时，必须区分已经退出、仍在运行和无法确认。Windows 用进程对象的等待状态判断，退出码 259 和退出码 23 的结果一致。Unix 先拒绝超出有符号 32 位范围的 PID，避免把进程号转成进程组查询。具体取舍见 §2.3。

验收分别保留 Windows 已退出子进程的句柄、创建和结束 Linux 私有进程组。正向与反向条件都要检查退出码及后续命令是否启动。测试无权等待的句柄时，两种方向都不得判断为满足。

## v0.12.0 文件存在与非空条件

标记文件常用零字节表达完成，导出文件则可能先创建再写入。`waitx --once file ready.txt` 只检查路径存在，`waitx --once --non-empty file ready.txt` 才要求普通文件至少有一个字节。条件满足时默认输出 `ready` 并返回 0，单次不满足返回 1。二者都不能证明写入已结束。

同机核对 Git for Windows 自带的 `test.exe`。`test -e ready.txt` 与 `test -s ready.txt` 均无输出，路径缺失时均返回 1。普通文件为零字节时分别返回 0、1，一个字节时均返回 0。waitx 同样区分存在和大小，但 `--non-empty` 还要求可以打开的普通文件，避免把目录长度、设备或无法确认的状态用作启动下游的依据。轮询稳定性与内容匹配另行选择。

兼容性变化见 §2.3.1。旧脚本若希望文件消失或清空后继续，须将 `--invert file` 改为 `--invert --non-empty file`。等待指定 PID 退出和等待同名进程出现仍是两种不同任务，帮助和进度提示均写明方向，`--invert` 同步改变提示。

## v0.11.3 HTTP 响应完整性与正文窗口

用本机回环桩声明 15 字节的正文，只发 7 字节后断开。Windows curl 8.23.0 的 `curl URL` 会写出这 7 字节并返回 18，`curl -I URL` 改发 HEAD，收到响应头即返回 0。正常发送 503 和完整正文时，curl 默认也返回 0。Waitx 继续用状态码判断就绪，默认 GET 还要求正文正常读完。服务只提供长连接时，如支持 HEAD，可以显式用 `waitx --once --method HEAD http URL`。

旧版读取超过 1 MiB 的正文后，每个新块都会触发整段窗口复制。现在状态不符即关闭响应，状态符合且未指定 `--contains` 时边读边丢弃，指定时循环覆盖尾部窗口，读完后最多重排一次。窗口上限沿用 1 MiB，传输长度不限。Go 的 [HTTP 客户端](https://pkg.go.dev/net/http#Client.Do)可能预读或在关闭后自行排空少量数据，不能据此推算网络流量。

旧版会把正文中断误作反向条件成立。状态符合后，正文截断、自动解压失败或读取超时都不能证明条件为否。此时 `--once` 正反向均返回 1，等待模式继续重试，总时限到期返回 124，均不执行后续命令。未收到响应头时的连接失败、单次无应答，以及已确定的非期望状态仍可满足 `--invert`。

验收使用回环服务核对状态码、HEAD、重定向、压缩、截断和持续发送的响应，检查取消、连接释放与后续命令次数。窗口用跨块、跨环、越界和尾部命中对照原始字节，并用 `BenchmarkHTTPContentWindow` 比较小正文与超过窗口数倍的正文分配量。

## v0.11.2 Linux 进程名与反向判断

Linux 的 `/proc/<pid>/comm` 在名字之后附加一个 LF。给受控进程命名为 `job`、`job\r`、`job\n` 或带空格的 `job `，读到的末尾分别是一个 LF、CR 加 LF、两个 LF 或空格加 LF。沿用 Pidofx 和 Proctree 的做法，只去掉内核附加的一个 LF。直接传给 `waitx --once name job` 的查询只匹配第一种。名称中的首尾空白也参与比较，旧脚本若曾用空格对齐参数，应先删掉多余空格。纯空白名字仍无效。

能看到一个命中就足以证明存在。已枚举的 PID 在读取前消失时跳过。若其他名字不可读，不能根据零命中证明进程已全部退出。此时 `--invert` 不会触发后续命令。单次检查无权限时返回 5，其余单项读取异常或短读返回 1 和 `process table incomplete`。等待模式重试，超时仍为 124。此检查只覆盖当前进程可见范围，无法发现系统完全隐藏的条目。

## v0.11.0 文件稳定观察

用于等待本地导出文件。先创建 ready.txt，再运行 `waitx file ready.txt --stable-for 500ms --interval 100ms --timeout 5s`。普通文件须在至少两次成功采样之间保持同一文件身份、长度和修改时间，且首末采样间隔达到指定时长。默认允许空文件。组合 `--non-empty` 时每次采样均须非空，组合 `--contains` 时每次采样均须在原内容窗口内命中。任一条件不满足、路径消失、替换、不可读或内容检查失败均重新计时。沿用轮询间隔及总超时，后续命令仅在条件满足后执行。

只支持 file，不能与 --once 或 --invert 组合，违反返回用法错误 2。--stable-for 接受正的 Go duration，格式错误、非正或溢出返回 invalid_input / 3。仅启用时 JSON result 增加 stable_for_ms，数值为要求的稳定毫秒数，last_message 标示本轮探测结果。成功 0，未在时限内稳定 124，未启用不增加字段。普通存在性检查仍接受目录。

读取内容时以打开后的普通文件句柄核实类型和大小，读后复核路径与文件身份。Unix 非阻塞打开，避免检查后被换为 FIFO 引起等待。仅用于本地文件，无法保证系统阻塞 I/O 可取消。轮询无法发现两次采样之间恢复原状的改写，也不承诺写入永久结束。需要严格完成信号时使用生产者发布的独立标记。回归覆盖稳定、增长、替换、删除重建、超时、内容和选项冲突。

## 现行契约

先选[探测条件](#23-各-kind-规则)。`pid` 等指定进程消失，`name` 等出现匹配进程。`--once` 只检查一次。批量目标见[标准输入](#25-stdin-批处理)。

[退出码表](#3-退出码表)区分未满足、等待超时和子命令返回值。`--` 后的命令在就绪后才启动，等待超时不限制它的运行时间。§2.0 记录版本差异，§2.4 保留历史回归示例，当前选项见[工具选项](#22-工具选项)。

### 等待截止与后续命令

`waitx [--invert] --timeout 2s <类型> <目标> [-- 命令 [参数...]]` 对七种条件使用同一个总时限。每次探测前和判定就绪前都检查剩余时间。先处理已收到的取消信号，再判定总时限。恰好到期或已经超时都返回 124，即使最后一次正向探测成功、反向条件成立或文件刚达到稳定时长。文本模式只向 stderr 报告超时。JSON 的 `ok` 和 `result.satisfied` 均为 `false`，`error.code` 为 `timeout`，保留探测次数和最后一次消息，省略 `result.exec`。两种模式均不启动后续命令。

单次网络探测无应答且总时限还有余量时，`--invert` 仍可据此就绪。HTTP 已收到期望状态后的正文读取超时属于观察不完整，不能据此就绪。`--timeout 0` 取消总时限，`--once` 只判定一次，两者的单次时限见 §2.2。沿用串行探测、原有上下文和文件采样状态，阻塞的系统调用可能延迟返回。按时就绪后只执行一次命令，子进程独立于等待时限。

验收用注入时钟固定在截止前、截止时和截止后，核对退出码、结果与执行次数。实物用本地静默 UDP 对照单次超时与总超时，用回环 TCP、HTTP 和本地文件核对正常就绪，另验权限失败、稳定窗口、信号取消和运行时间长于等待时限的子进程。

## v0.10.3 日常使用

根帮助首例为 `waitx --once file .`。只检查一次当前目录是否存在。条件不满足时返回 1，不持续等待。未知选项、缺值和无效选项值在标准错误中用中文说明。保留原有机器错误消息、默认结果、退出码和参数语义。

## v0.10.2 依赖维护范围

沿用既有完整能力与 CLI、JSON 字段、退出码及默认行为。共享模块升级为 x/net v0.62.0、x/text v0.43.0、x/sys v0.49.0，本工具仅把实际链接的依赖计为运行依赖。

本工具 Windows/Linux 均实际链接 x/sys v0.49.0；x/net 与 x/text 只在共享模块图，不计为本工具运行依赖。
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线
> 当前实现：`xutils-go/cmd/waitx/` 与 `xutils-go/internal/waitx/{cli,core,output}`。历史版本变更见§2.0；能力范围见v0.10.0章节，既有输出失败契约与验收见v0.10.1章节，v0.10.2 的依赖记录见文首，现行依赖见 `xutils-go/go.mod`。

## 1. 一句话定位

waitx 等待文件、网络服务或进程满足条件，可在条件成立后执行一次外部命令。支持文件、TCP、HTTP、PID、Unix流套接字、进程名和UDP七类目标；默认等待30秒、每秒检查一次。使用 `--once` 只检查一次，使用 `--invert` 等待相反条件。

核心边界（防止功能膨胀）：

- 只做「等待 / 一次检查」，不做通用表达式引擎（无 CEL/Starlark/JSONPath/脚本条件，§6）。
- 不把 retryx 的命令重试、退避、退出码白名单、stderr 匹配合并进来（那是 retryx 的领域，§6）。
- 探测本身是只读的；不创建/删除文件、不发带请求体的方法（允许 GET 缺省与 HEAD；v0.9 可选 `Authorization: Basic` 头）、不杀进程（Unix `kill(pid, 0)` 不送达信号）。缺 `--` 时不 spawn，行为与 v0.1 完全一致。
- `--` 之后的外部命令只在探测成功后执行一次；不做重试、不把 `--timeout` 套到子进程。
- 时钟、文件系统、网络、进程、套接字都是 I/O，不是纯函数；测试必须注入或夹具化，禁止拿真实公网当门禁。

### 1.1 对标与取舍

在 Ubuntu 的 GNU coreutils 9.7 上，`gnutimeout 1s true` 无输出、返回 0，换成 `false` 返回 1，`gnutimeout 0.05s sleep 1` 返回 124，命令不存在时诊断写入 stderr 并返回 127。这里使用 `gnutimeout` 区分同机的 uutils `timeout`。Waitx 沿用超时码，但只限制等待阶段。例如 `waitx --timeout 1s file . -- sleep 2` 在当前目录就绪后允许命令运行两秒。

| 工具 | 核心能力 | waitx 采纳 | waitx 不采纳 |
|------|----------|------------|--------------|
| GNU `timeout` | 给**已在跑的命令**加墙钟，超时杀进程，退出码 124 | 等待超时退出码 **124** 的语义对齐 | `--timeout` 只约束探测，不套到后续命令；执行阶段收到取消信号时清理本任务子进程组或Job |
| `wait-for-it` | 等 `host:port` TCP；可选 `--` 后续命令；默认超时 15s | TCP 探测、`--timeout` / `--interval` 轮询；**v0.2 采纳就绪后 `--` exec** | 不只做 TCP |
| Wait4X | 子命令 `tcp` / `http` / `file` 等，功能面很宽 | 七种目标类型；HTTP 期望状态码；`--insecure`；http `--user` Basic | 不做成子命令树；不做 Redis/MySQL 等应用协议；不做并行多目标；不做杀进程 / 按 PID 复用消歧；不加 `--ipv4`/`--ipv6`；不做请求体 / 非 GET/HEAD |
| `inotifywait` / fsnotify | 内核/平台文件事件 | 无（统一轮询，七种 kind 同一模型） | 事件驱动监视是 watchfile（C++ 线）的领域；waitx 不替代 inotify |
| `until curl …; do sleep; done` | 任意命令当条件 | 无 | 那是 retryx；waitx 只用内置探测当条件，`--` 命令是就绪后的副作用而不是探测本身 |
| Docker `healthcheck` / K8s probe | 编排器内探活 | HTTP 2xx、TCP connect 的直觉 | 不做编排、不做 YAML、不做存活/就绪双探针 |

入口采用 `waitx [选项] <类型> <目标>`。根帮助介绍常见任务和全部类型；`waitx <类型> --help` 或 `waitx <类型> <目标> --help` 显示该类型适用的选项。外部命令放在 `--` 后，其 `--help` 等参数原样传递。

不采用的平坦替代：

- **URI 唯一入口**（`file:///C:/Temp/ready.txt`）：早期方案提过，Windows 路径不友好，v0.1 不用。
- **互斥 flag**（`--file` / `--tcp` / `--http`）：属于 conventions 要避免的互斥动作型选项。

## 2. 命令面

```
waitx [选项] <kind> <target>
waitx [选项] udp <host> <port>
waitx [选项] <kind> <target> -- 命令 [命令参数...]
```

`command` 字段恒等于工具名 `waitx`（对齐 sizex / retryx / timex 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| `kind` | 必填；大小写不敏感，规范化为小写后必须是 `file` / `tcp` / `http` / `pid` / `unix` / `name` / `udp`；其它值 → 用法错误（退出码 **2**） |
| `target` | 必填；语义随 kind（见 §2.3）；缺省 → 用法错误（退出码 **2**） |
| `--` 后的命令 | 可选。缺 `--`：不执行外部命令（v0.1 行为）。有 `--` 但后面没有命令 → 用法错误（退出码 **2**） |

无 `--` 时多余位置参数仍为用法错误（退出码 **2**）。`udp` 例外：无 `--` 时允许 `udp <host:port>` **或** `udp <host> <port>` 两种位置写法（与 portcheck 相同）；其它 kind 仍恰好一个 target。有 `--` 时以 `--` 为界：`--` 之前是 kind 与 target（`udp` 的 target 仍可以是一个或两个位置参数），`--` 之后全部交给子进程（原样透传，含 `/` 与 `\`）。

### 2.0 版本分期

<details>
<summary>展开历次版本的能力与兼容差异</summary>

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | `file` / `tcp` / `http` 三种探测、`--timeout` / `--interval` 轮询、`--once` 一次检查、`--contains`（file/http）、`--expect-status`、`--insecure`、JSON 机器轨 | 最小可用集；已实现、合入 master 并以 `waitx-v0.1.0` 打标签发布 |
| v0.2（已发布） | 探测成功后执行 `--` 后面的命令；缺 `--` 时行为与 v0.1 完全一致 | 已实现、合入 master 并以 `waitx-v0.2.0` 打标签发布 |
| v0.3（已发布） | `--invert`：等到条件为否；缺省不加则与 v0.2 完全一致；可与 `--once` / `--` 组合 | 已实现、合入 master 并以 `waitx-v0.3.0` 打标签发布 |
| v0.4（已发布） | 探测种类 `pid`：等到该 PID 不存在；`--invert` 等到进程存在；缺省 `file`/`tcp`/`http` 与 v0.3 完全一致；可与 `--once` / `--invert` / `--` 组合 | 已实现、合入 master 并以 `waitx-v0.4.0` 打标签发布 |
| v0.5（已发布） | http 探测：`--method GET\|HEAD`（缺省 GET）与可重复 `--header <Name>:<Value>`；缺省不加则与 v0.4 的 GET 兼容 | 已实现、合入 master 并以 `waitx-v0.5.0` 打标签发布 |
| v0.6（已发布） | 探测种类 `unix`：等到 AF_UNIX 流套接字可 connect；缺省 `file`/`tcp`/`http`/`pid` 与 v0.5 完全一致；可与 `--once` / `--invert` / `--` 组合 | 已实现、合入 master 并以 `waitx-v0.6.0` 打标签发布 |
| v0.7（已发布） | 探测种类 `name`：等到至少有一个匹配进程存在；匹配对齐 pidofx v0.1；`--invert` 等到该名都不在；缺省 `file`/`tcp`/`http`/`pid`/`unix` 与 v0.6 完全一致；可与 `--once` / `--invert` / `--` 组合 | 已实现、合入 master 并以 `waitx-v0.7.0` 打标签发布 |
| v0.8（已发布） | 探测种类 `udp`：发一次空 UDP 数据报并等到应答（对齐 portcheck v0.3）；`host:port` 或 `host port`；超时 / ICMP 拒绝均不满足；可与 `--once` / `--invert` / `--` 组合；不加 `--ipv4`/`--ipv6`（DualStack `udp`）；缺省 `file`/`tcp`/`http`/`pid`/`unix`/`name` 与 v0.7 完全一致 | 已实现、合入 master 并以 `waitx-v0.8.0` 打标签发布 |
| v0.9（已发布） | http 探测：`--user <name:password>` 发出 `Authorization: Basic <base64>`；仅 GET/HEAD，无请求体；缺 `:` 或空用户 → **3**；其它 kind → **2**；可与 `--method` / `--header` / `--once` / `--invert` / `--` 组合；缺省不加则与 v0.8 完全一致 | 已实现、合入 master 并以 `waitx-v0.9.0` 打标签发布 |
| v0.9.1（已合入） | 无新 flag | 只修 UDP 取消时阻塞 Read 立即返回，以及每次 HTTP Clone Transport 在所有返回路径关闭空闲连接；envelope `version` 为 `0.9.1` |
| **v0.9.2（历史维护版）** | 无新 flag | 修复 `--user` 无冒号错误回显输入值，保持退出码 3；修复信号取消后被 invert 判为成功并执行后续命令，保持信号码 130/143；补齐两平台资源/错误/信号/优化产物验收，不覆盖旧标签 |
| v0.10.0（本版） | 按类型帮助、三shell补全、执行取消与敏感信息保护 | 完整范围及验收见文末 |
| v1.0+（仅记录不实现） | 事件驱动文件监视、请求体 / 非 GET/HEAD、多目标并行、杀进程、按 PID 复用消歧、地址族旗标 | 见 §6 |

</details>

v0.9 兼容说明：不传 `--user` 时命令行、探测规则、人类轨 ready 行、`--` exec 与 v0.8 相同（当时 envelope `version` 升为 `0.9.0`）；http 缺省仍发 **GET**、不加 Authorization。`--user` / `--method` / `--header` 仅修饰 `http` kind。JSON / 人类轨 / `-v` **不得**打印明文密码（可打 username）。后续扩展**不得**把 waitx 做成 retryx、pidofx、portcheck 或 GNU `timeout`，也不得抽与 portcheck / pidofx 的公共库（conventions §5：现在没有相同且会一起变的代码）。不加请求体、非 GET/HEAD、`--ipv4`/`--ipv6`。

v0.9.1 兼容：命令面、退出码、探测是否满足的规则与 JSON 字段形状与 v0.9.0 相同（envelope `version` 升为 `0.9.1`）。补丁只改变两件事：context 取消后 UDP Read 不再堵到最初 deadline；每次 http 探测结束时回收该次 Clone 的空闲连接。不覆盖 `waitx-v0.9.0`。不新增 flag，不改 `go.mod`、依赖或 workflow。

v0.9.2 兼容：缺冒号的 `--user` 错误只提示格式，不回显可能含密码的输入；空用户名仍退出 3，非 HTTP 仍退出 2。无新 flag、JSON 字段、依赖或 CI 变化；envelope `version` 为 `0.9.2`。保留 v0.9.1 的 UDP 取消和 HTTP 空闲连接回收能力，并补齐 Windows/Linux 完整验收。信号结果优先于就绪/反向探测结果，不允许在取消后启动 `--` 命令；后续子进程不受等待 timeout 约束。macOS 未在本批实跑，原发布承诺不变。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `WaitReport`。有 `--` 时命令 stdout 改走 stderr，stdout 只放 envelope（对齐 retryx） |
| `-q, --quiet` | 只输出结果本身：抑制 stderr 进度；无 `--` 时 stdout 仍写 ready 行；有 `--` 时命令自身 stdout/stderr 仍透传；JSON 轨不受 `-q` 影响；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出每次探测摘要；`-vv` 追加拨号地址、HTTP 状态行、文件大小 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `waitx 0.12.1` |

**不提供 `--dry-run`**：探测是只读的；`--` 子进程的副作用由命令自身负责（对齐 retryx）。`--dry-run` 对调度器无意义、不实现。HTTP GET/HEAD 若被服务端做成写操作，属服务端契约问题，不在 waitx 边界内。

### 2.2 工具选项

| 选项 | 短 | 类型 | 默认 | 说明 |
|------|-----|------|------|------|
| `--timeout <duration>` | `-t` | duration | `30s` | 总**等待**墙钟。`0` 表示不限时（可被 Ctrl+C 打断）。非法格式 → 退出码 **3**。负值 → 退出码 **2**。不约束 `--` 子进程 |
| `--interval <duration>` | `-i` | duration | `1s` | 失败探测之后、下一次探测之前的间隔。必须 `> 0`；`0` 或负值 → 退出码 **2**。非法格式 → 退出码 **3** |
| `--once` | | bool | `false` | 只探测一次，不等待：满足 → 0（若有 `--` 则再 exec），不满足 → **1**（不 spawn）。与 `--timeout` / `--interval` 的组合见下 |
| `--non-empty` | | bool | `false` | 仅 `file`，要求可打开的普通文件大小大于 0。可配合 `--stable-for` 或 `--invert`。与 `--contains` 同用或用于其他类型返回 2 |
| `--stable-for <duration>` | | duration | 不启用 | 仅 `file`，稳定时长须为正，不能与 `--once` 或 `--invert` 合用。须在总截止前确认稳定 |
| `--contains <text>` | | string | （空=不启用） | `file` / `http`：目标内容须含该 **字面量子串**（UTF-8，非正则）。空字符串 → 退出码 **2**。用于 `tcp` / `pid` / `unix` / `name` / `udp` → 退出码 **2** |
| `--expect-status <codes>` | | []int | （空=任意 2xx） | 仅 `http`：逗号分隔精确状态码，如 `200` 或 `200,204`。空=200–299。用于非 http → 退出码 **2**。非整数 → 退出码 **3** |
| `--insecure` | `-k` | bool | `false` | 仅 `https`：跳过 TLS 证书校验。用于 `http://` 或非 http kind → 退出码 **2** |
| `--method <GET\|HEAD>` | | string | `GET` | 仅 `http`：探测方法。缺省 **GET**（与 v0.4 兼容）。大小写不敏感，规范化为大写。未知 method（含 POST/PUT/PATCH/DELETE/空串）→ 退出码 **2**。用于 file/tcp/pid/unix/name/udp → 退出码 **2** |
| `--header <Name>:<Value>` | | []string | （空=不另加头） | 仅 `http`：自定义请求头，**可重复**，按出现顺序全部发送（同名多次则多次 Add）。以第一个 `:` 分割；名称与值两端空白 trim。缺 `:` 或 trim 后名称为空 → 退出码 **3**。空值合法（`X-Token:`）。用于 file/tcp/pid/unix/name/udp → 退出码 **2** |
| `--user <name:password>` | | string | （空=不加认证） | 仅 `http`：HTTP Basic。以第一个 `:` 分割；用户名 trim 后必须非空。缺 `:` 或空用户 → 退出码 **3**。空密码合法（`name:`）。发出 `Authorization: Basic <base64(user:password)>`（UTF-8）。用于 file/tcp/pid/unix/name/udp → 退出码 **2**。与 `--header` 同现时 `--user` 覆盖 `Authorization`。JSON / 人类轨 / `-v` 不得打印明文密码（可打 username） |
| `--invert` | | bool | `false` | 等到条件为**否**（§2.3.1）。仅翻转可判定结果。`pid` 缺省等到不存在，加本 flag 等到存在。`udp` 缺省等到应答，加本 flag 等到无应答。可与 `--once` / `--` 组合 |

Duration 格式与 retryx 相同：Go `time.ParseDuration`（`500ms`、`2s`、`1m30s`）。

**`--once` 与超时/间隔**：

- `--once`：恰好一次探测；`--interval` 忽略。
- `--once` 且 `--timeout` 为默认或正值：该次探测的拨号/HTTP/UDP 超时取 `--timeout`。
- `--once` 且 `--timeout 0`：该次探测超时固定为 `5s`（避免对黑洞地址无限 SYN / UDP 读）。
- 非 `--once`：总墙钟为 `--timeout`（`0`=不限时）；单次拨号/HTTP/UDP 超时 = `min(--interval, 剩余总超时)`，避免探测重叠。

**探测节奏**（非 `--once`）按探测结束后的结果决定。时限内满足即成功，未满足则从本次探测结束起等待 `--interval`，最长等到总截止。到期后不再发起新探测，退出码 **124**。

### 2.3 各 kind 规则

#### `file <path>` — 等到路径存在（可选非空、内容或稳定性条件）

- 满足条件：路径存在（`os.Stat` 成功，跟随符号链接，文件或目录均可）。
- `--non-empty` 根据打开句柄的大小判定，空白或单个零字节也算有内容。先排除特殊文件，再打开目标，确认是普通文件。重新检查路径指向同一文件且长度、修改时间均未变后才使用该大小，不扫描内容。`--contains` 的子串必须非空，已隐含内容要求，两者不叠加。
- `--contains`：路径必须是可读取的普通文件（或可打开的符号链接目标）；内容按 UTF-8 解释，含给定子串即满足。目录或非文件 → 本探测视为未满足（继续等），不立即报退出码 3。
- 内容窗口：文件 ≤ 1 MiB 读全部；更大则只读 **尾部 1 MiB**（日志「Application started」场景）。未在窗口内找到不算满足。
- 权限不足（存在但 `--contains` 打开失败为 permission）→ 该探测记 `permission_denied`；`--once` 时退出码 **5**，等待模式继续重试直到超时（权限可能稍后恢复）。
- Windows 路径同时接受 `/` 与 `\`。

#### `tcp <host:port>` — 等到 TCP 可连接

- `target` 必须是 `host:port` 或 `[ipv6]:port`；端口 1–65535 的十进制整数。
- 满足条件：TCP 三次握手成功，随后立刻关闭；**不发送应用数据**。
- 连接被拒绝、超时、DNS 暂时失败、无路由：均视为未满足，继续等（服务可能尚未起来）。`--once` 时上述情况退出码 **1**，不是 4。
- 非法 host/port 语法或端口越界：输入无效（退出码 **3**），**不进入**等待循环。
- 不支持 `udp:` 方案前缀、裸主机名无端口。UDP 用 kind `udp`，不是 `tcp`。Unix 流套接字用 kind `unix`，不是 `tcp`。

#### `http <url>` — 等到 HTTP 探活成功

- `target` 必须是带 scheme 的 URL：`http://` 或 `https://`；缺 scheme 或其它 scheme → 退出码 **3**。
- 方法缺省 **GET**（与 v0.4 兼容）。`--method GET|HEAD` 大小写不敏感，规范化为大写；未知 method（含 POST/PUT/PATCH/DELETE、空串）→ 用法错误（退出码 **2**）。
- `--header <Name>:<Value>` 可重复；以第一个 `:` 分割，名称与值 trim；全部按顺序 `Header.Add`。缺 `:` 或 trim 后名称为空 → 输入无效（退出码 **3**）。空值合法。
- `--user <name:password>`：仅 `http`。以第一个 `:` 分割；用户名 trim 后必须非空。缺 `:` 或空用户 → 输入无效（退出码 **3**）。空密码合法。发出 `Authorization: Basic <base64(user:password)>`（UTF-8，标准库 `SetBasicAuth`）。与 `--header` 同现时先 Add 自定义头，再 `Set` Authorization，故 `--user` 覆盖同名头。
- `--method` / `--header` / `--user` 仅对 `http` 合法；用于 `file` / `tcp` / `pid` / `unix` / `name` / `udp` → 用法错误（退出码 **2**）。
- 不跟随重定向（3xx 除非出现在 `--expect-status` 否则不算满足）。
- 默认期望状态码 200–299，`--expect-status` 存在时改为精确匹配列表。状态不符即返回 `status N`，不等待正文。状态符合后，需读到正常 EOF 才能判定就绪或缺少子串。
- `--contains` 按 UTF-8 字节做字面匹配。正文至多 1 MiB 时检查全文，更长时只检查最后 1 MiB。按 Go `net/http` 交付的正文计算，自动解压 gzip 时使用解压后的字节。HEAD 按空窗口匹配。
- `-vv` 的 `body skipped` 表示状态不符，Waitx 未主动读取正文。读完后，未指定 `--contains` 时报告实际读取的正文字节数，指定时报告用于匹配的窗口长度。
- TLS：默认用系统 CA；`--insecure` 仅对 `https://` 跳过校验。
- 连接失败、TLS 失败、非期望状态码、body 不含子串：未满足。DNS 暂时失败同样未满足（与 tcp 一致）。401/403 按状态码规则判定（缺省非 2xx 即未满足）。
- 不做请求体、非 GET/HEAD 方法。JSON / 人类轨 / `-v` 不得打印明文密码（可打 username；不得回显 `Authorization` 头或 base64 凭证）。HTTP 是 I/O；测试用 `httptest` 校验 Authorization 头，禁止公网门禁。桩要求 Basic 时：有 `--user` 且凭证正确 → 退出 **0**；无 `--user` 的 `--once` → 退出 **1**。
- 每次探测 `Clone` 出独立 `http.Transport`。成功、状态不符、缺子串、读失败、拨号失败等**所有返回路径**都必须 `CloseIdleConnections`，不得把该次 keep-alive 空闲连接留到进程退出。收到响应时先关闭响应体，再关空闲连接。回收测试只用 `httptest` localhost，禁止公网。

#### `pid <pid>` — 等到该 PID 不存在（v0.4）

`waitx --once pid 1234` 检查进程是否退出。已退出或不存在时输出 `ready` 并返回 0，`last_message` 为 `not found`。仍在时返回 1，`last_message` 为 `alive`。加 `--invert` 后只在确认仍在时成功。每次探测只检查当前 PID，两次探测之间号码可能被复用，不能保证对应同一进程。

PID 只接受无符号的正十进制整数。Windows 保留 DWORD 范围 1–4294967295，Unix 限于有符号 `pid_t` 的正值 1–2147483647。输入非法或越界时返回 3 和 `invalid_input`，不探测、不运行后续命令。`--contains`、`--expect-status`、`--insecure`、`--method`、`--header`、`--user` 用于 `pid` 返回 2。

Windows 的 [GetExitCodeProcess](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-getexitcodeprocess) 在进程仍在运行时返回状态值 259，应用也可能以 259 退出。Waitx 用 `OpenProcess(SYNCHRONIZE)` 打开进程，在同一句柄上调用 [WaitForSingleObject](https://learn.microsoft.com/en-us/windows/win32/api/synchapi/nf-synchapi-waitforsingleobject)，等待时长为零。`WAIT_OBJECT_0` 表示已退出，即使其他调用方还保留句柄。`WAIT_TIMEOUT` 表示仍在运行。只有打开时的 `ERROR_INVALID_PARAMETER` 视为 PID 不存在。

Unix 使用 [kill(pid, 0)](https://man7.org/linux/man-pages/man2/kill.2.html) 检查存在性，不发送信号。成功或 `EPERM` 表示存在，僵尸进程也算存在。`ESRCH` 表示不存在。负数可能指定进程组，因此在调用前拒绝会截断成负数的输入。

无法判断状态时，正反向都不执行后续命令。Windows 拒绝访问时，`--once` 返回 5 和 `permission_denied`，其他查询异常返回 1 和 `not_ready`，`last_message` 为 `process status unknown`。等待模式继续重试，超时返回 124。

#### `unix <path>` — 等到 AF_UNIX 流套接字可 connect（v0.6）

套接字是 I/O（路径存在不等于可 connect、监听方可能稍后起来、Windows 是否支持 AF_UNIX 是运行时事实），禁止当纯函数，禁止用 TCP 假装。

- `target` 为文件系统路径（Windows 同时接受 `/` 与 `\`）；JSON / 人类轨回显用户原文。trim 后为空 → 输入无效（退出码 **3**），**不进入**等待循环。
- 满足条件：对路径做 AF_UNIX **流套接字** `connect` 成功（Go `net.DialContext(ctx, "unix", path)`），随后立刻关闭；**不发送应用数据**。
- 路径不存在、存在但不是流套接字、连接被拒绝、超时：均视为未满足，继续等。`--once` 时上述情况退出码 **1**，不是 4。
- `--contains` / `--expect-status` / `--insecure` / `--method` / `--header` / `--user` 用于 `unix` → 用法错误（退出码 **2**）。
- `--invert`：连不上即满足（与 tcp 同一集合：拒绝、超时、路径不存在、非套接字）。
- 可与 `--once` / `--invert` / `--` 组合；`--` 仍仅在本应退出 **0** 之后 spawn。
- 平台口径（必须写死）：
  - **Linux / macOS**：AF_UNIX 始终支持，真探测。
  - **Windows**：运行时探测 OS 是否支持 AF_UNIX（创建 `AF_UNIX` + `SOCK_STREAM` 套接字后立刻关掉，不绑定路径）。支持则真探测。不支持 → **进入等待循环前** 退出码 **3**，`error.code=unsupported_platform`，`result=null`。命令级测试 skip 并注明。**禁止**用 TCP 环回假装 Unix 套接字。
- 不做 Linux 抽象命名空间套接字（不以 `@` 名称为契约入口）；不做 `unixgram` / `unixpacket` / UDP。smoke 只跑 `--once` 对一个不存在的路径（必须能结束），**不得**无 `--once` 等待一个永不出现的套接字。

#### `name <process>` — 等到至少有一个匹配进程存在（v0.7）

进程枚举是 I/O（快照非原子、进程可在两次探测之间出现/消失、PID 复用），禁止当纯函数。不杀进程、不按 PID 复用消歧。不改 pidofx 源码、不抽公共匹配库。

- `target` 为进程名。Linux 下按进程名原始字节匹配，`result.target` 保留合法 UTF-8 输入，非法字节沿用 JSON 编码器的替换规则，人类轨对控制字符和首尾空白使用带引号的单行转义。trim 后为空 → 输入无效（退出码 **3**），**不进入**等待循环。
- 缺省（无 `--invert`）满足条件：本次快照里 **至少有一个** 匹配进程。
- `--invert` 满足条件：本次快照未见匹配进程，且可见进程的名字没有读取缺口。
- `--once` 且完整扫描后零匹配 → 退出码 **1**（**写死，不是 124**）。`--once` 且至少一命中 → **0**。smoke 只跑 `--once` 对一个肯定不存在的名字，**不得**无 `--once` 等待一个永不出现的名字。
- `--contains` / `--expect-status` / `--insecure` / `--method` / `--header` / `--user` 用于 `name` → 用法错误（退出码 **2**）。
- 可与 `--once` / `--invert` / `--` 组合；`--` 仍仅在本应退出 **0** 之后 spawn。
- 匹配对齐 pidofx v0.1 名字规则（**不**启用 pidofx 的 `--command-line` 子串，不匹配完整路径）：
  - **Windows**：Toolhelp `szExeFile`，**大小写不敏感**。查询可带或不带 `.exe`（`explorer` 匹配 `explorer.exe`；`explorer.exe` 亦匹配）。ASCII 折叠（A–Z），不做完整 Unicode case fold。
  - **Linux**：`/proc/<pid>/comm` **精确匹配**、**大小写敏感**。内核 comm 最长 15 字节，截断后的名字才是匹配键。消失中的 PID 跳过（`/proc` 非原子）。
  - **macOS**（交叉编译可运行）：`sysctl kern.proc.all` 的 `p_comm` 精确匹配、大小写敏感。pidofx 不覆盖 Darwin；本机未实跑不得声称 Darwin 运行通过。
- 探测只读：不打开进程做写入、不杀进程。
- 整次进程表无法枚举（快照失败）→ 该探测记 `permission_denied`；`--once` 时退出码 **5**，等待模式继续重试直到超时。
- 不做按 PID 复用消歧、不按 cmdline 匹配、不把 `name` 做成第二份 pidofx。

#### `udp <host:port>` / `udp <host> <port>` — 等到收到一次 UDP 应答（v0.8）

网络是 I/O（应答、ICMP 不可达、过滤黑洞、双栈解析均是运行时事实），禁止当纯函数，禁止把超时当成功。对齐 portcheck v0.3 的一次性空数据报口径，**不改** portcheck 源码、不抽公共探测库。waitx 尚无地址族旗标，本版**不加** `--ipv4`/`--ipv6`，只用 DualStack 网络名 `udp`。

- `target` 必须是 `host:port` / `[ipv6]:port`，**或**分开的 `<host> <port>`（与 portcheck 两种写法相同）。端口 1–65535 的十进制整数；主机 trim 后非空。双参数时规范化目标为 `net.JoinHostPort(host, port)`（IPv6 带方括号）；单参数回显用户原文。
- 满足条件：对规范化目标发**一次**空 UDP 数据报（载荷长度 **0**，无应用数据），并收到任意 UDP 应答（含 0 长度）。随后立刻关闭。`last_message=replied`。只发一次、不重试、不解析应答内容（不是 banner）。
- 明确拒绝：ICMP 不可达 / 端口拒绝（Unix 常见 `connection refused`；Windows 常见 reset / forcibly closed → `last_message=port unreachable`）视为未满足，继续等。`--once` 时退出码 **1**，不是 4、不是 124。
- **超时**：读截止到期且无应答 → 未满足，`last_message=timeout`。nmap 式 `open|filtered` 一律为「否」，**不得把超时当成功**。`--once` 时退出码 **1**（写死，不是 124）。
- v0.9.1：UDP 的阻塞 Read/Write 不观察 context。探测开始时若 context 有 deadline，仍把它设到连接上。context 被取消（父级取消或提前结束）时，必须立刻把该 deadline 收到过去，使阻塞 Read 返回，**不得**继续等到最初设下的 deadline。由此产生的截止错误仍缩短为 `last_message=timeout`。取消测试用 `net.Pipe` 或 fake conn，禁止公网。
- DNS 暂时失败、无路由：均视为未满足（与 tcp 一致）。`--once` 时退出码 **1**。
- 非法 host/port 语法、空主机、端口越界、裸主机名无端口：输入无效（退出码 **3**），**不进入**等待循环。
- 不支持 `udp:` 方案前缀、Unix socket、端口范围、CIDR。不提供 `--tcp` 对照 flag：TCP 仍是独立 kind `tcp`。
- `--contains` / `--expect-status` / `--insecure` / `--method` / `--header` / `--user` 用于 `udp` → 用法错误（退出码 **2**）。
- `--invert` 在单次探测无应答时可满足，包括拒绝、单次超时、DNS 暂时失败和无路由。普通等待的总时限到期时返回 124。
- 可与 `--once` / `--invert` / `--` 组合；`--` 仍仅在本应退出 **0** 之后 spawn。
- 平台口径：Go `net.Dialer` 的 `"udp"`（DualStack）。Windows / Unix 均实探测。交叉编译成功 ≠ 该平台运行验证通过。
- 测试自建本机 UDP 应答桩（ListenPacket 回显），禁止公网门禁。smoke 只跑 `--once` 对 127.0.0.1 无监听高位端口（必须能结束，期望退出 **1**），**不得**无 `--once` 等待一个永不应答的端口。

#### 2.3.1 `--invert` — 等到条件为否（v0.3；v0.4 对 `pid`、v0.6 对 `unix`、v0.7 对 `name`、v0.8 对 `udp` 同样适用）

缺省不加 `--invert` 时，上列正向规则不变（**含** `pid` 的「等到不存在」、`name` 的「等到至少一命中」、`udp` 的「等到应答」）。加上之后，waitx 等到**正向探测不满足**（可与 `--once` / `--` 组合）。`--timeout` / `--interval` / 探测节奏与正向相同，只翻转「何为满足」。

| kind | invert 满足（条件为否） | invert 未满足（条件仍为是） |
|------|-------------------------|------------------------------|
| `file` | 路径不存在 | 路径存在，含空文件、目录和特殊文件 |
| `file --non-empty` | 路径不存在或普通文件大小为 0 | 普通文件大小大于 0 |
| `file --contains` | 路径不存在或完整采样窗口内未命中 | 窗口内命中指定子串 |
| `tcp` | 连不上（拒绝、超时、DNS 暂时失败、无路由；与正向「未满足」同一集合） | TCP 三次握手成功 |
| `http` | 非期望状态、连接或 TLS 失败、响应头超时，或完整正文的窗口未命中 | 正向探测满足，或已收到期望状态但正文读取失败 |
| `pid` | 确认该 PID 仍在（`alive`） | 已退出、不存在或无法确认状态 |
| `unix` | 连不上（路径不存在、非套接字、拒绝、超时；与正向「未满足」同一集合） | AF_UNIX 流套接字 connect 成功 |
| `name` | 可见进程的名字读取完整且 **零匹配**（`not found`） | 至少有一个匹配进程（`alive`） |
| `udp` | 收不到应答（拒绝、超时、DNS 暂时失败、无路由；与正向「未满足」同一集合） | 收到任意 UDP 应答（`replied`） |

文件探测有三种结果，满足、未满足和无法判断。仅前两种可以翻转。

- 默认跟随符号链接。首次 `os.Stat` 确认目标不存在（包括断链），允许反向成功。空文件依旧存在，只有显式要求 `--non-empty` 或非空子串时，空文件才不满足正向条件。
- `--non-empty` 和 `--contains` 遇目录或特殊文件报告 `not a regular file`。打开或读取失败、打开后路径被替换、观察被中断时同样无法判断。正反向均不放行，不执行后续命令。单次返回 1，权限不足返回 5，持续等待则重试至满足条件、超时或收到信号。
- 网络反向成功只说明本次探测没有满足所选条件。拒绝连接、解析失败或单次无应答均无法证明服务已停止。达到总截止时间或 HTTP 正文读取不完整时，不得启动后续命令。

`--once` + `--invert`：条件为否 → **0**；条件仍为是 → **1**（不 spawn）。等待模式：直到条件为否或墙钟超时 **124**。`--` 仍仅在本应退出 **0** 之后 spawn。

### 2.4 历史完整示例契约（保留回归；当前帮助按任务分层）

以下示例真实可运行。契约是命令行、输出结构与退出码；耗时为示意，测试不锁死精确毫秒。HTTP 的命令级测试用本地 `httptest`，不把公网当门禁。`hostname` 在 Windows / Unix 均为 PATH 可执行文件（不用 `echo`：它在 Windows 上是 cmd 内建）。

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
# → stdout: 单个 JSON envelope，ok=true，result.kind="file"，result.satisfied=true，无 exec 字段
# → 退出码: 0
```

示例 5 — 就绪后执行命令：

```bash
waitx --once file . -- hostname
# → stdout: hostname 的输出（无 waitx ready 行）
# → 退出码: 0（探测成功且 hostname 退出 0）
```

示例 6 — `--invert` 一次检查：文件不存在则成功：

```bash
waitx --invert --once file ./gone.txt
# → 文件不存在：stdout 一行 ready，退出码 0
```

示例 7 — `--invert` 一次检查：路径已存在则失败：

```bash
waitx --invert --once file .
# → stdout: （无结果行）
# → stderr: waitx: file . not ready (exists)
# → 退出码: 1
```

示例 8 — 一次检查：不存在的 PID（`--once` 立即成功，不会挂死）：

```bash
waitx --once pid 999999
# → 该 PID 不存在：stdout 一行 ready，退出码 0
```

示例 9 — 一次检查：自身 PID 仍在（`--once` 立刻失败，**写死退出码 1，不是 124**）。历史帮助把 `<pid>` 换成 `os.Getpid()`；回归测试仍覆盖真实存活PID：

```bash
waitx --once pid <本进程 pid>
# → stdout: （无结果行）
# → stderr: waitx: pid <pid> not ready (alive)
# → 退出码: 1
```

示例 10 — 一次检查：HTTP HEAD（关闭端口，与示例 3 同口径，复制即可运行）：

```bash
waitx --once --method HEAD http http://127.0.0.1:1/
# → stdout: （无结果行）
# → stderr: waitx: http http://127.0.0.1:1/ not ready (...)
# → 退出码: 1
```

示例 11 — 一次检查：自定义请求头（关闭端口，复制即可运行；实际把头发出去由 httptest 覆盖）：

```bash
waitx --once --header X-Waitx:1 http http://127.0.0.1:1/
# → stdout: （无结果行）
# → stderr: waitx: http http://127.0.0.1:1/ not ready (...)
# → 退出码: 1
```

示例 12 — 一次检查：不存在的 Unix 套接字路径（`--once` 立即结束，不会挂死）。OS 支持 AF_UNIX 时退出 1；Windows 不支持 AF_UNIX 时退出 3（`unsupported_platform`），测试按能力分支断言：

```bash
waitx --once unix ./no-such-waitx.sock
# → 支持 AF_UNIX：stdout 无结果行；stderr not ready；退出码 1
# → 不支持 AF_UNIX：stderr 说明 unsupported_platform；退出码 3
```

示例 13 — 一次检查：不存在的进程名（`--once` 立即结束，不会挂死）：

```bash
waitx --once name no-such-waitx-proc-xyz
# → stdout: （无结果行）
# → stderr: waitx: name no-such-waitx-proc-xyz not ready (not found)
# → 退出码: 1
```

示例 14 — `--invert` 一次检查：该名进程都不在则成功：

```bash
waitx --invert --once name no-such-waitx-proc-xyz
# → stdout: 一行 ready，退出码 0
```

示例 15 — 一次检查关闭 UDP 端口（`host:port`；通常无应答或 ICMP 拒绝，不得把超时当成功）：

```bash
waitx --once --timeout 2s udp 127.0.0.1:1
# → stdout: （无结果行）
# → stderr: waitx: udp 127.0.0.1:1 not ready (...)
# → 退出码: 1
```

示例 16 — 一次检查关闭 UDP 端口（`host port` 分开写，与示例 15 同口径）：

```bash
waitx --once --timeout 2s udp 127.0.0.1 1
# → stdout: （无结果行）
# → stderr: waitx: udp 127.0.0.1:1 not ready (...)
# → 退出码: 1
```

示例 17 — `--invert` 一次检查：UDP 无应答则成功：

```bash
waitx --invert --once --timeout 2s udp 127.0.0.1:1
# → stdout: 一行 ready，退出码 0
```

示例 18 — 一次检查：HTTP Basic（关闭端口，复制即可运行；实际 `Authorization: Basic` 由 httptest 覆盖）：

```bash
waitx --once --user waitx:secret http http://127.0.0.1:1/
# → stdout: （无结果行）
# → stderr: waitx: http http://127.0.0.1:1/ not ready (...)
# → 退出码: 1
```

### 2.5 stdin 批处理

**不支持** `-` 从 stdin 读入多条目标。见 §6。有 `--` 时子进程继承 waitx 的 stdin。

### 2.6 就绪后 `--` 执行命令（v0.2）

外部命令必须放在 `--` 之后（conventions §1.1）。

**何时 spawn**：仅当探测本应退出 **0**（正向条件已满足，或 `--invert` 下条件为否）之后。下列情况**不** spawn：`--once` 不满足（**1**，含 `--invert` 时条件仍为是）、等待超时（**124**）、`--once` 且 `file --contains` 权限不足（**5**，invert 不把权限失败当成消失）、用法/输入错误（**2** / **3**）。

**LookPath 时机**：必须在探测成功**之后**，不能预先查 PATH。合法场景：`waitx file ./ready.sh -- ./ready.sh`（文件与可执行文件是同一路径，等它出现再 exec）。

**子进程 I/O**：

| 模式 | 子进程 stdout | 子进程 stderr | waitx 自身 |
|------|---------------|---------------|------------|
| 人类轨 | 透传到 waitx stdout | 透传到 waitx stderr | **不**再写 ready 行到 stdout（避免与命令输出混流）；进度仍在 stderr |
| `--json` | 改走 stderr（对齐 retryx） | 透传到 stderr | stdout 只放 envelope；`--json` 隐含 quiet |

**等待超时与执行取消**：探测成功后，外部命令不受剩余 `--timeout` 预算约束。执行阶段收到SIGINT/SIGTERM时，Unix向本任务独立进程组转发信号，最多1秒宽限后终止组内剩余进程；Windows终止私有Job。正常成功结束保留后台程序。主动脱离进程组或Job的进程不在保证范围。

**退出码透传**（对齐 retryx §5.2 / §8，不另猜口径）：

| 场景 | waitx 退出码 |
|------|----------------|
| 无 `--` 且探测成功 | **0** |
| 探测成功且命令退出 0 | **0** |
| `--once` 探测不满足 | **1**（不 spawn） |
| 命令非 0 | **透传该码**（含恰好为 2/3/124/127 的碰撞；`--json` 的 `error.code` 消歧） |
| `LookPath` 失败 | **127**，`error.code=command_not_found` |
| `Start()` 失败（找到但无法启动） | **126**（shell 惯例：found but not executable） |
| 等待超时 | **124** |

「透传」与固定退出码的关系同 retryx：若命令退出码恰好为 2/3/124/127，调用方无法单从退出码区分 waitx 自身错误与命令透传——这是有意设计，`--json` 轨的 `error.code` 可消歧。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。透传码不是固定语义。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 条件已满足（或 `--invert` 下条件为否）且（无 `--`，或 `--` 命令退出 0）。含 `--once pid` 且该 PID 不存在；含 `--once name` 且至少一命中；含 `--invert --once name` 且零匹配；含 `--once udp` 且收到应答；含 `--invert --once udp` 且无应答 |
| 1 | 一般性失败 / 结果为否 | `--once` 且本次探测不满足（文件不存在、TCP 连不上、HTTP 未达期望、**pid 仍在**、**unix 套接字连不上**、**name 零匹配**、**udp 无应答/拒绝/超时**；`--invert` 时则为条件仍为是：文件仍在且非空、TCP 可连、HTTP 仍为期望状态、**pid 不存在**、**unix 仍可连**、**name 仍有命中**、**udp 仍有应答**）；自身 PID 的 `--once`、不存在进程名的 `--once`、关闭 UDP 端口的 `--once` 走本码，**不是 124**；不 spawn |
| 2 | 用法错误 | 未知 flag、缺 `kind`/`target`、非法 kind、负超时、间隔 ≤0、`--contains` 空串或用于 tcp/pid/unix/name/udp、`--expect-status` / `--insecure` / `--method` / `--header` / `--user` 用于错误 kind、未知 `--method`、有 `--` 但缺少命令、无 `--` 时多余参数 |
| 3 | 输入无效 | duration 无法解析、`--expect-status` 非整数、tcp/udp host:port 语法/端口非法、http URL 非法或缺 scheme、pid 非正整数或越界、`--header` 缺 `:` 或名称为空、`--user` 缺 `:` 或用户名为空、unix 路径为空、name 进程名为空、Windows 不支持 AF_UNIX（`unsupported_platform`） |
| 4 | 资源不存在 | **不占用**：目标不存在是「未就绪」而不是「参数所指资源缺失」；等待走 124，`--once` 走 1。命令未找到走 **127**（shell 惯例），不是 4 |
| 5 | 权限不足 | `--once` 文件内容无法读取、Windows 无权检查 PID、进程表无法枚举或 Linux 未见匹配且有进程名无权读取。等待模式继续重试，不启动后续命令 |
| 10–63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | 非 `--once` 且在 `--timeout` 内条件从未满足（`--timeout 0` 时本码不因墙钟触发）。不 spawn |
| 126 | 找到但无法启动 | 探测成功后 `exec.Command.Start()` 失败（shell 惯例） |
| 127 | 命令未找到 | 探测成功后 `LookPath` 失败 |
| 透传 | 命令退出码 | 探测成功且命令退出非 0 |

信号处理（不占用自定义段）：等待阶段收到 SIGINT/SIGTERM 时停止等待，退出 130 / 143（shell 惯例），**不**记为 124，**不** spawn。

v0.9 实际可能出现的退出码：**0、1、2、3、5、124、126、127、130、143，以及命令透传值**。退出码 4 预留不出现。`--user` 不新增自定义退出码。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"waitx"`。`ok` 等于最终进程退出码是否为 0。

成功（`--once file .`，无 `--`，无 `exec` 字段）：

```json
{
  "tool": "waitx",
  "version": "0.12.1",
  "command": "waitx",
  "ok": true,
  "result": {
    "kind": "file",
    "target": ".",
    "satisfied": true,
    "once": true,
    "invert": false,
    "attempts": 1,
    "elapsed_ms": 1.2,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "exists"
  },
  "error": null
}
```

就绪后执行成功（`--once file . -- hostname`）：

```json
{
  "tool": "waitx",
  "version": "0.12.1",
  "command": "waitx",
  "ok": true,
  "result": {
    "kind": "file",
    "target": ".",
    "satisfied": true,
    "once": true,
    "invert": false,
    "attempts": 1,
    "elapsed_ms": 1.2,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "exists",
    "exec": {
      "argv": ["hostname"],
      "exit_code": 0
    }
  },
  "error": null
}
```

`--once` 不满足（`ok=false`，`result` 仍保留探测快照，无 `exec`）：

```json
{
  "tool": "waitx",
  "version": "0.12.1",
  "command": "waitx",
  "ok": false,
  "result": {
    "kind": "tcp",
    "target": "127.0.0.1:1",
    "satisfied": false,
    "once": true,
    "invert": false,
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
  "version": "0.12.1",
  "command": "waitx",
  "ok": false,
  "result": {
    "kind": "file",
    "target": "./ready.txt",
    "satisfied": false,
    "once": false,
    "invert": false,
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

探测成功但命令未找到（退出码 127；`satisfied=true`，带 `exec`）：

```json
{
  "tool": "waitx",
  "version": "0.12.1",
  "command": "waitx",
  "ok": false,
  "result": {
    "kind": "file",
    "target": ".",
    "satisfied": true,
    "once": true,
    "invert": false,
    "attempts": 1,
    "elapsed_ms": 1.2,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "exists",
    "exec": {
      "argv": ["nonexist-waitx-cmd-xyz"],
      "exit_code": 127
    }
  },
  "error": {
    "code": "command_not_found",
    "message": "executable not found: nonexist-waitx-cmd-xyz"
  }
}
```

探测成功但命令非 0：`ok=false`，`result.exec.exit_code` 为该码，`error.code` 为 `command_failed`。用法 / 输入错误：`result` 为 `null`，`error.code` 为 `usage_error` / `invalid_input`。

`--once pid 999999`（进程不存在，缺省即满足）：

```json
{
  "tool": "waitx",
  "version": "0.12.1",
  "command": "waitx",
  "ok": true,
  "result": {
    "kind": "pid",
    "target": "999999",
    "satisfied": true,
    "once": true,
    "invert": false,
    "attempts": 1,
    "elapsed_ms": 1.2,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "not found"
  },
  "error": null
}
```

`--invert --once file ./gone.txt`（文件不存在，条件为否）：

```json
{
  "tool": "waitx",
  "version": "0.12.1",
  "command": "waitx",
  "ok": true,
  "result": {
    "kind": "file",
    "target": "./gone.txt",
    "satisfied": true,
    "once": true,
    "invert": true,
    "attempts": 1,
    "elapsed_ms": 1.2,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "not found"
  },
  "error": null
}
```

`--once unix ./no-such-waitx.sock`（OS 支持 AF_UNIX，套接字不存在）：

```json
{
  "tool": "waitx",
  "version": "0.12.1",
  "command": "waitx",
  "ok": false,
  "result": {
    "kind": "unix",
    "target": "./no-such-waitx.sock",
    "satisfied": false,
    "once": true,
    "invert": false,
    "attempts": 1,
    "elapsed_ms": 1.2,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "no such file or directory"
  },
  "error": {
    "code": "not_ready",
    "message": "unix ./no-such-waitx.sock not ready (no such file or directory)"
  }
}
```

Windows 不支持 AF_UNIX 时：`result` 为 `null`，`error.code` 为 `unsupported_platform`，退出码 **3**。

`--once name no-such-waitx-proc-xyz`（零匹配，缺省不满足）：

```json
{
  "tool": "waitx",
  "version": "0.12.1",
  "command": "waitx",
  "ok": false,
  "result": {
    "kind": "name",
    "target": "no-such-waitx-proc-xyz",
    "satisfied": false,
    "once": true,
    "invert": false,
    "attempts": 1,
    "elapsed_ms": 1.2,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "not found"
  },
  "error": {
    "code": "not_ready",
    "message": "name no-such-waitx-proc-xyz not ready (not found)"
  }
}
```

`--once udp 127.0.0.1:1`（无应答或 ICMP 拒绝；`last_message` 可能是 `timeout` / `port unreachable` / `connection refused`）：

```json
{
  "tool": "waitx",
  "version": "0.12.1",
  "command": "waitx",
  "ok": false,
  "result": {
    "kind": "udp",
    "target": "127.0.0.1:1",
    "satisfied": false,
    "once": true,
    "invert": false,
    "attempts": 1,
    "elapsed_ms": 15.4,
    "timeout_ms": 30000,
    "interval_ms": 1000,
    "last_message": "timeout"
  },
  "error": {
    "code": "not_ready",
    "message": "udp 127.0.0.1:1 not ready (timeout)"
  }
}
```

本机应答桩收到回包时：`ok=true`，`satisfied=true`，`last_message=replied`，`error=null`。双参数 `udp 127.0.0.1 1` 的 `target` 为规范化后的 `127.0.0.1:1`。

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `WaitReport`。`--timeout 0` 时 `timeout_ms` 为 `null`。无 `--` 时不输出 `exec`（`omitempty`）。v0.3 增加 `invert`（缺省 `false`）。v0.4 的 `kind` 增加 `"pid"`。v0.5 不新增 result 字段：`--method` / `--header` 与 `--expect-status` 一样折叠进 `satisfied` + `last_message`。v0.6 的 `kind` 增加 `"unix"`。v0.7 的 `kind` 增加 `"name"`。v0.8 的 `kind` 增加 `"udp"`。v0.9 不新增 result 字段：`--user` 同样折叠进 `satisfied` + `last_message`，**不得**把密码写入 result。v0.9.1 也不新增 result 字段。不传 `--user` 时其余字段语义与 v0.8 相同。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `kind` | string | 非空 | `"file"` / `"tcp"` / `"http"` / `"pid"` / `"unix"` / `"name"` / `"udp"` |
| `target` | string | 非空 | 用户给定的目标原文 |
| `satisfied` | bool | 非空 | 等待条件是否已满足（`--invert` 时表示条件为否） |
| `once` | bool | 非空 | 是否 `--once` |
| `invert` | bool | 非空 | 是否 `--invert` |
| `attempts` | integer | 非空 | 实际探测次数 |
| `elapsed_ms` | float | 非空 | 墙钟耗时（毫秒）；不含 `--` 子进程耗时 |
| `timeout_ms` | float | 可空 | 配置的 `--timeout`，0 时为 `null`。单次检查按 §2.2 限制探测 |
| `non_empty` | bool | 可省略 | 仅启用 `--non-empty` 时报告 `true`，只用于 `file`。`last_message` 报告观察结果 `empty` 或 `non-empty`，稳定性检查优先报告其进展 |
| `stable_for_ms` | float | 可省略 | 仅启用 `--stable-for` 时报告要求的稳定时长 |
| `interval_ms` | float | 非空 | 配置的间隔（`--once` 时仍报告配置值） |
| `last_message` | string | 非空 | 最后一次探测的简短说明（如 `exists` / `empty` / `not found` / `connected` / `status 200` / `connection refused` / `alive` / `replied` / `timeout` / `port unreachable`） |
| `exec` | object | 可空 | 仅探测成功后尝试执行 `--` 命令时出现 |
| `exec.argv` | []string | 非空 | 用户给定的命令与参数原文 |
| `exec.exit_code` | integer | 非空 | 子进程退出码；未找到为 127；Start 失败为 126 |

`--expect-status`、`--contains`、`--insecure`、`--method`、`--header`、`--user` 不单独占 result 字段；是否满足已折叠进 `satisfied` + `last_message`。`--user` 的密码不得出现在任何 JSON 字段。

### 4.3 错误码（error.code）

`not_ready` · `timeout` · `usage_error` · `invalid_input` · `unsupported_platform` · `permission_denied` · `command_not_found` · `command_failed`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `not_ready` | 1 | `--once` 且条件不满足（含 `--invert` 时条件仍为是） |
| `timeout` | 124 | 普通等待达到或超过总时限 |
| `usage_error` | 2 | flag / kind / 选项组合非法、未知 `--method`、`--user` 用于非 http、缺 `--` 命令、无 `--` 多余参数 |
| `invalid_input` | 3 | duration / URL / host:port / udp `host port` / 状态码列表 / pid / `--header` / `--user` 缺 `:` 或空用户 / unix 空路径 / name 空进程名无法解析 |
| `unsupported_platform` | 3 | Windows 且 OS 不支持 AF_UNIX（`unix` kind，进入等待循环前） |
| `permission_denied` | 5 | `--once` 文件内容探测权限不足、Windows 无权检查 PID、进程表无法枚举或 Linux 未见匹配且有进程名无权读取 |
| `command_not_found` | 127 | 探测成功后命令未找到 |
| `command_failed` | 透传该次命令退出码（Start 失败为 126） | 探测成功后命令非 0 或无法启动 |

用法 / 输入错误 / 不支持平台：`result` 为 `null`。

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨成功（无 `--`） | 一行：`<kind>  <target>  ready  <elapsed>` | 进度（`waitx:` 前缀）；`-q` 抑制进度 |
| 人类轨成功（有 `--`） | 仅子进程 stdout（无 ready 行） | 进度 + 子进程 stderr；`-q` 抑制 waitx 进度，命令输出仍透传 |
| 人类轨失败（探测） | 无 | `waitx:` 错误/未就绪/超时 |
| 人类轨失败（命令未找到 / Start 失败） | 无 | `waitx:` 错误 |
| 人类轨失败（命令非 0） | 子进程 stdout | 子进程 stderr；waitx 不额外打印（透传即结果） |
| `--json` 无 `--` | 单个 envelope | 无进度（`--json` 隐含 quiet） |
| `--json` 有 `--` | 单个 envelope（含 `result.exec`） | 无 waitx 进度；命令 stdout 改走 stderr |

颜色仅用于人类轨 stderr 进度：探测中黄色、就绪绿色、超时/用法错误红色。不依赖颜色传达唯一信息。

## 5. 平台与编码规则

- 所有文本（`--contains`、文件/HTTP 体、路径参数、`--user` 凭证、`--` 参数）按 UTF-8 处理（conventions §4）。不做编码探测。
- Windows 路径同时接受 `/` 与 `\`；JSON / 人类轨的 `target` 与 `exec.argv` 回显用户原文，不做分隔符改写。
- 换行：`--contains` 按原始字节/UTF-8 子串匹配，不把 CRLF 规范成 LF；跨平台测试需各有一条 CRLF 与 LF 夹具。
- TCP：使用 Go `net.Dialer` 的 `"tcp"`；Windows / Unix 均连 IPv4/IPv6（系统解析器决定 DualStack）。本版不加 `--ipv4`/`--ipv6`。
- UDP：使用 Go `net.Dialer` 的 `"udp"`（DualStack）。发一次空数据报再读应答。Windows ICMP 端口不可达常表现为 reset / forcibly closed；Unix 常为 `connection refused`。超时 `last_message=timeout`，不算成功。网络是 I/O：命令级测试用本机应答桩与关闭端口的 `--once`，禁止公网。
- HTTP/TLS：标准库 `net/http`；缺省 GET，可选 HEAD、自定义头与 `--user` Basic（`SetBasicAuth`，UTF-8）；系统证书库因平台而异，`--insecure` 是跨平台逃逸舱。HTTP 是 I/O：命令级测试用 `httptest` 校验 Authorization 头，禁止公网门禁。输出不得含明文密码。
- 文件存在性跟随符号链接（`os.Stat`）。Windows junction / reparse 按 Go `os.Stat` 行为；不断言 Win32 独有语义。
- 子进程：标准库 `os/exec` + `LookPath`；Windows 上无 PATH 的名字按 Go `LookPath` 补 `.exe` 规则。跨平台显式用例：`--` 参数中的 `/` 与 `\`。
- 进程存在性见 §2.3 `pid`。Windows 用 `OpenProcess` 和 `WaitForSingleObject`，Unix 用 `kill(pid, 0)`。PID 复用、僵尸、权限均是 I/O。
- 进程名枚举：Windows Toolhelp `szExeFile`；Linux `/proc/<pid>/comm`；macOS `sysctl kern.proc.all` 的 `p_comm`。匹配规则见 §2.3 `name`。进程枚举是 I/O：名字匹配函数可单测；命令级测试用 `--once` 对不存在名与对本进程名。
- Unix 流套接字：Go `net.Dialer` 的 `"unix"` 网络。Linux / macOS 始终真探测。Windows 先探测 AF_UNIX 能力，不支持则退出码 3，不用 TCP 假装。套接字是 I/O：命令级测试用 `net.Listen("unix", 短临时路径)` 或缺失路径的 `--once`；OS 不支持时 skip 并注明。
- 时钟、文件系统、网络、进程、套接字均为 I/O：单测用可注入时钟、探测接口与 `Runner`；命令级测试用临时目录、本地监听端口、本地 unix 套接字、`httptest`、本机 `hostname`、`os.Getpid()`、已退出子进程 PID、不存在的进程名、本机 UDP 应答桩与关闭 UDP 端口。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做通用表达式引擎（CEL / Starlark / regex 条件 / JSONPath / `jq` 断言）。`--contains` 只做字面量子串。
- ❌ 不做对 retryx 的功能合并：不把用户命令当探测条件、不做退避策略、不做退出码白/黑名单、不做 stderr 正则重试。等命令成功请用 retryx；等端口/文件/HTTP 再用 `--` 启动下一步请用 waitx。
- ❌ 不用 `--timeout` 终止已启动的子进程。执行阶段的信号取消见 §2.6。
- ❌ 不做 `inotifywait` / fsnotify 事件环（那是 watchfile 的领域）；七种 kind 统一轮询。
- ❌ 不做多目标 AND/OR、并行等待。`--invert` 已在 v0.3 落地；`pid` 已在 v0.4 落地；http `--method` / `--header` 已在 v0.5 落地；`unix` 已在 v0.6 落地；`name` 已在 v0.7 落地；`udp` 已在 v0.8 落地；http `--user` Basic 已在 v0.9 落地。v0.9.1 不新增能力。
- ❌ 不做杀进程、按 PID 复用消歧、cmdline 子串匹配（那是 pidofx `--command-line`）、`unixgram` / 抽象命名空间套接字、Redis/SQL 等应用协议探活、地址族旗标（`--ipv4`/`--ipv6`）。
- ❌ 不做请求体、非 GET/HEAD 方法（POST/PUT/PATCH/DELETE 等）。Basic 只发 Authorization 头，不跟请求体。
- ❌ 不做 stdin 批处理、配置文件、man 页。通过 `--completion` 输出 Bash、Zsh 和 PowerShell 补全脚本。
- ❌ 不提供 `--dry-run`（探测只读；命令副作用归命令自身，对齐 retryx）。
- ❌ 不改 retryx / sizex / portcheck / pidofx 源码与 golden。不抽跨工具共享进程库或 UDP 探测库。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数、`--` 分隔） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx 同一解析器。pflag 版本保持（无新 module） | N/A |
| `net` | TCP / UDP / Unix 流套接字 dial | 标准库 | — | `Dialer` + 超时覆盖 tcp / unix / udp kind；UDP 发空数据报再 Read | N/A |
| `net/http` + `crypto/tls` | HTTP(S) GET/HEAD、可选自定义头、可选 `--user` Basic、可选跳过校验 | 标准库 | 第三方 resty 等 | 探活不需要重型客户端；HEAD / Header / `SetBasicAuth` 标准库即可 | N/A |
| `os` / `io` | 文件 stat / 限量读 | 标准库 | — | file kind | N/A |
| `golang.org/x/sys` | Windows `OpenProcess` / Toolhelp；Unix `kill`；Windows AF_UNIX 能力探测；Darwin `sysctl` 进程表 | v0.50.0 | 标准库 `syscall`（deprecated） | 继续使用成熟平台 API，本批按共享依赖下限维护版本 | N/A |
| `os/exec` | 就绪后 LookPath + 启动用户命令 | 标准库 | 抽共享进程库；复制 retryx `process.go` | 无子进程超时、无 stderr 正则；复制口径不复制 retryx 文件 | N/A |
| `time` | duration 解析、间隔、墙钟 | 标准库 | — | 与 retryx 同一 duration 方言；时钟经接口注入 | N/A |
| `context` | 总超时与单次探测取消 | 标准库 | — | `WithTimeout` / `WithDeadline`；子进程用独立 Background，不被等待预算取消 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 sizex | N/A |
| `net/http/httptest` | 命令级 HTTP 夹具 | 标准库 | — | **仅测试，不入发布物** | N/A |

不引入 fsnotify、Cobra、表达式引擎、重试库。本批共享依赖任务维护 `go.mod` / `go.sum`，实际链接范围见文首。UDP 应答桩用标准库 `net.ListenPacket`，不依赖 portcheck 的 `udptest` 包。

### 7.2 历史交叉点文件（v0.9.1 最小范围）

| 文件 | v0.9.1 | 说明 |
|------|--------|------|
| `xutils-go/go.mod` | **不改** | 无新 module、无依赖变更 |
| `scripts/smoke.ps1` | 改 | 只把 `--version` 期望改为 `waitx 0.9.1`；不改 `ValidateSet`、不追加用例 |
| `README.md` | 改 | 工具状态表 waitx 行升到 v0.9.1，说明补丁只修 UDP 取消与 HTTP 空闲连接 |
| `docs/conventions.md` | 未改 | §5 `src/Waitx` 与 Go 线冲突仅在本文档指出 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 不抽共享进程库或 UDP 探测库 |

不改 retryx / sizex / portcheck / pidofx 行为与 golden。

## 8. 发布配置（Go 线）

发布目标为 Windows x64 和 Linux x64。按[Go 质量检查](../development/go-quality.md)在目标平台验证。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/waitx.exe ./cmd/waitx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/waitx     ./cmd/waitx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `waitx.exe` |
| `linux-x64` | `waitx` |

- 历史版本 `0.10.2`，独立附注标签 `waitx-v0.10.2`；保留 `waitx-v0.10.1` 及全部历史标签。本地附注标签与远端发布分层记录，不覆盖旧标签。
- `-V/--version` 输出 `waitx 0.12.1`。
- 项目位置：`xutils-go/cmd/waitx/` + `xutils-go/internal/waitx/{cli,core,output}`（对齐 retryx 的工具内分层，避开 sizex 已占用的 `internal/{cli,core,output}`）。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。跨平台显式用例：路径分隔符、CRLF/LF 的 `--contains`、TCP 本机环回、`--` 后执行 `hostname`、file 存在和非空条件的正反向执行次数、`--once pid` 对不存在 PID 与自身 PID、http `--method HEAD` / `--header` / `--user` 用 `httptest`（桩要求 Basic：有 `--user` 退出 0，无则 `--once` 退出 1）、`--once unix` 对不存在路径（无 AF_UNIX 则 skip）、`--once name` 对不存在名（退出 1）与对本进程名、`--once udp` 对关闭端口（退出 1）与本机应答桩（`last_message=replied`）、`udp host port` 双参数。v0.9.1 追加：`net.Pipe` 上 context 取消必须在最初 deadline 之前返回（`last_message=timeout`）；`httptest` localhost 上成功与未满足路径都必须看到连接关闭。禁止公网。未在某平台实跑不得声称该平台运行通过。

## v0.10.0 任务帮助、补全与执行取消

版本完整包包含任务帮助、独立补全和以下已复现安全修复；没有删除既有探测或把原功能限制为新版任务。

本包解决两项常用任务：等待自建文件/服务就绪后运行程序，等待指定进程退出。默认30秒等待、1秒轮询，单条件目标；探测本身不消费stdin，`--`后的外部程序继承stdin，argv直接传递而不经shell。既有file/tcp/http/pid/unix/name/udp、筛选和双轨字段/退出码保持。根帮助按任务和目标分组，`waitx <类型> --help`只显示该类型相关筛选，去协议术语、版本历史和大量失败例；历史完整退出码仍留设计文档。

新增独立管理选项`--completion bash|zsh|pwsh`：只打印指定shell脚本，不执行目标、不探测网络，不读取stdin；必须独立使用（与其他选项/位置参数/外部命令混用退出2，stdout为空、stderr说明修正）。出现在`--`后的同名命令参数不被截获。脚本可补选项、类型及固定枚举值，不推断密码、不运行用户输入。真实Bash/Zsh/PowerShell加载与补全消费验证后才能交付；先就近实现，在三个消费者验证重复事实后再提取小组件。

已复现v0.9.2执行阶段Ctrl+C被waitx接收却不传递给外部程序，原负例保留。执行阶段继续接收既有SIGINT/SIGTERM：Unix启动独立进程组，向组转发信号，最多1秒宽限后终止整组，并清理快速父退出后仍在组内的后代；Windows挂起启动→加入私有Job→恢复，任何隔离失败都终止尚未恢复的进程并报错。取消显式终止私有Job，不影响无关进程。取消使用既有130/143，正常子进程退出码仍透传；探测timeout不限制后续命令。

正常成功结束不额外杀用户启动的后台服务；Windows Job正常结束仅关闭句柄，不设置KILL_ON_JOB_CLOSE，取消仍必须TerminateJob整树。独立脱离进程组/Job的进程不在可保证范围，不能把正常后台保留当作取消遗留允许。仅测试自建子孙与合成参数/秘密，不发信号给用户真实程序。

验收为Windows/Linux全Go module test/vet、优化产物version/help/全部当前帮助例/两任务/原smoke，三shell实际消费，忽略信号的子孙/快速父退出/隔离或spawn失败/取消返回码/无关哨兵/参数原样传递/HTTP秘密不泄露等负例。仅统计测试数或纯文案不构成本包完成。

URL中`http://name:password@host/`的认证密码原先出现在ready行和JSON目标中，本版只在显示层替换为`xxxxx`，请求仍使用原URL完成Basic认证。坏URL、缺冒号的请求头错误不回显输入值，避免合成秘密出现在错误/详细诊断。HTTP查询参数与一般内容不是自动识别的秘密，使用者仍应避免把凭据放入URL查询；`--user`仍不进入报告。回归覆盖普通、`-v`、`-vv`和JSON，以及失败/超时路径。

当前根帮助4条业务示例、3条补全输出示例，七类帮助各2条，均由真实二进制运行；UDP负例显式限制200ms，避免平台对关闭端口的不同处理导致演示长时间等待。历史十八例不再堆在根帮助，原有功能回归全部保留。无参数/多目标仍报可修正的用法错误，单目标是既有定位；stdin供后续程序原样使用，不隐式读作目标列表。

实现依据为[Go os/exec契约](https://pkg.go.dev/os/exec)、[Windows Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)、[AssignProcessToJobObject](https://learn.microsoft.com/en-us/windows/win32/api/jobapi2/nf-jobapi2-assignprocesstojobobject)与[Zsh官方补全系统](https://zsh.sourceforge.io/Doc/Release/Completion-System.html)。不通过shell解释外部argv，Windows仅用官方Toolhelp/ResumeThread API恢复自己创建的挂起进程；测试注入隔离失败后验证从未恢复且无挂起残留。Unix保证进程组内后代，Windows保证私有Job内后代；主动脱离隔离边界的程序不在保证范围。

## v0.10.1 Windows标准输出失败修复（2026-11-24设计）

已发布0.10.0真实OS负例：Windows JSON在stdout读端关闭后已打印“输出错误”却返回0，人读也返回0且没有输出错误诊断。0.10.1把waitx自身的stdout写错误统一记录，Windows两轨、quiet、help/version/类型帮助/补全及错误报告写失败返回1并仅向可用stderr解释；不能在已开始的JSON后追加第二份JSON。普通检查/超时/取消/子命令透传退出码仍遵循已有契约，结果无法交付时优先返回输出失败1。

记录器只用于waitx自身结果，不包裹外部命令的原stdout，不添加额外管道，不改变stdin、后台任务、参数与信号。Unix保留已有SIGPIPE/shell141惯例；本工具无私有历史spool，不为统一数字而修改SIGPIPE处理。保持0.10.0所有能力、帮助例、HTTP隐私、三shell补全与取消保证，不扩命令面或JSON schema，旧0.10.0标签/产物永久保留。

验收使用真实os.Pipe关闭读端，覆盖Windows JSON成功/未就绪/用法/输入/解析/人读/quiet/版本/根与类型帮助/补全等分支，逐项验证非0及stderr错误诊断；Unix同矩阵验证SIGPIPE，不以假Writer替代OS行为。保留原样argv/stdin、正常后台、真实取消、HTTP密码、全部当前帮助例与三shell消费回归，两平台完整Go module test/vet、优化产物smoke。
