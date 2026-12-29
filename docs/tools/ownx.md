# ownx — 只读查询本机资源的持有者与进程资源

> 状态：v0.14.0 按监听地址核对持有者 · 技术栈：C++（CMake + vcpkg）· 版本目标：0.14.0 · 日期：2026-12-29

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 现行契约

按资源找持有者从[命令面](#2-命令面)选端口、文件或模块。已知 PID 时，`files` 查打开的文件，`socket` 查套接字，`maps` 查[进程映射](#111-结果命令与错误)。句柄关闭后，映射仍可能存在。

用 [`--diagnostics`](#v0110-只读可见性诊断)区分可见范围内未命中和访问受限，结合[退出码](#3-退出码表)与[平台限制](#5-平台与编码规则)判断。§2.0 追溯早期查询，§11 补全映射契约。

<details>
<summary>早期方案和版本沿革</summary>

> 早期设计。v0.1 已发布平坦式 `ownx <port>` 查 TCP LISTEN。v0.2 已发布 `ownx port` 别名与 `ownx file`。v0.3 已发布 `ownx dll`。v0.4 已发布 `ownx pid`。v0.5 已发布 `ownx service`。v0.6 把 `ownx udp <port>` 从 §10 升格为本版定稿：列出占用该 UDP 端口的进程（`pid` + `name` + `proto=udp`）。JSON `command=udp`。只查本机谁在听该 UDP 端口，不是扫描器。无人占用 → 退出码 **1**（`error.code` 写死 `no_holder`，**禁止**复用 `no_listener`）。非法 port → **3**。Windows：`GetExtendedUdpTable`（`UDP_TABLE_OWNER_PID`）。Linux：`/proc/net/udp` + `udp6` inode 反查。**禁止** UDP connect 探测（那是 portcheck `--udp`）。保持 `ownx <port>` / `ownx port` 仍只查 TCP LISTEN，与 v0.5 兼容。只读，不杀进程、不关句柄、不停服务。不做 explain / release / ESTABLISHED TCP / 杀进程 / Linux systemd / macOS 真实现。不改 pidofx / proctree / portcheck。
> v0.6.1 是补丁：不新增 flag、不升 minor、不改依赖或 workflow。只修复 Windows `ownx dll` 在单 PID 模块枚举超时后、后台线程稍后结束时进程 HANDLE 无人关闭的问题。调用 `process_loaded_module_bounded` 后句柄所有权交给 worker；worker 在枚举返回后、发布完成状态前恰好 `CloseHandle` 一次。调用方无论 Hit / Miss / Timeout 都不再关闭。永久阻塞的枚举继续持有有效 HANDLE，不提前关闭。每 PID 约 200ms 超时、跳过语义、退出码与输出不变（envelope `version` 升为 `0.6.1`）。
> v0.6.2 是补丁：不新增 flag、不升 minor、不改依赖或 workflow。只修复 Linux TCP 端口查询把同一 socket inode 收成一个 PID 的问题。`inode_to_pid` 改为该 inode 对应去重后的多个 PID；`ownx <port>` / `ownx port` 对共享监听 socket 的每个持有进程各生成一条记录，再沿用既有 pid / family / address 排序去重。Windows 端口枚举、UDP、file、dll、pid、service 路径不变，v0.6.1 的句柄所有权修复保持不变。envelope `version` 升为 `0.6.2`。
> v0.7.0 新增 `ownx socket <pid>`：按进程查看可见 TCP/UDP 端点与 TCP 状态。旧 `ownx pid <pid>` 仍只查 TCP LISTEN，schema 不变。Linux `ownx udp <port>` 对同一 inode 展开全部可见且去重后的持有 PID。不做 kill / release / 全部打开文件 / systemd / macOS 后端。envelope `version` 为 `0.7.0`。
> v0.8.0 让 `ownx service <name>` 在 Linux 上查出 systemd 服务的主进程（一条 `pid` + `name`）。`/run/systemd/system` 不存在（`sd_booted()` 的 `access(..., F_OK)` / `ENOENT` 语义）→ 退出码 **3**、`unsupported_platform`、消息「未检测到 systemd」。单元名接受 `foo` 或 `foo.service`；其它单元后缀、含 `/`、空名或控制字符 → **3** `invalid_input`。`result.service` 保留用户原文。查询为 `systemctl show --no-pager --property=LoadState,ActiveState,SubState,MainPID -- <unit>.service`（`posix_spawnp` 传 argv，不经 shell；子进程 `LC_ALL=C` 且 `LANGUAGE=C`；stdin 为 `/dev/null`；stdout/stderr 有界捕获）。`LoadState=not-found` → **4** `not_found`；`ActiveState` 不是 `active` 或 `MainPID=0` → **1** `not_running`（与 Windows 同一 code）；有主进程 → **0**，`name` 取 `/proc/<pid>/comm`。D-Bus 拒绝访问 → **5**；`systemctl` 不可执行或总线不可用 → **3**。其它查询失败为 **1** `io_error`，不得伪装成 `not_running`。只输出 MainPID 一行，不展开 cgroup，不启停、不写 cgroup。Windows SCM 与其它子命令不变。macOS 仍为 `unsupported_platform`。不引入 libsystemd / sd-bus。envelope `version` 为 `0.8.0`。
> v0.9.0 新增只读 `ownx files <pid>`：列出该进程当前打开的文件和目录。`ownx file <path>` 回答「谁占用这个路径」；`ownx files <pid>` 回答「这个进程开了哪些文件」。两者不共用 `error.code`：无人占用路径仍是 `no_holder`，进程存在但没有可列出的文件是 `no_file`。PID 校验与 `ownx pid` / `ownx socket` 相同：`0`、非数字、溢出 → **3** `invalid_input`（发生在枚举之前）；进程不存在 → **4** `not_found`。不新增过滤 flag。Linux 遍历 `/proc/<pid>/fd`，只保留绝对路径；`socket:` / `pipe:` / `anon_inode:` 不列出（套接字用 `ownx socket`）。Windows 用 `NtQueryInformationProcess(ProcessHandleInformation)` 枚举句柄，只对 `FILE_TYPE_DISK` 取最终路径，避免对管道调用 `GetFinalPathNameByHandleW` 卡死。权限不足整次返回 **5**，不返回部分结果。没有句柄的内存映射文件不列出；DLL 映像用 `ownx dll`。macOS 仍为 **3** `unsupported_platform`。既有 `ownx <port>` / `port` / `udp` / `file` / `dll` / `pid` / `socket` / `service` 的行为、JSON 形状和退出码不变，只把 envelope `version` 升为 `0.9.0`。
> 与 portcheck 分界：portcheck 是连不连得上；ownx 是谁占用该端口 / 某进程在听哪些 TCP 端口 / 某进程打开了哪些文件 / 某服务对应哪个进程。
> 与 pidofx 分界：pidofx 按进程名查 PID；ownx 按监听端口、打开的文件、已加载模块反查进程，按 PID 反查其 TCP LISTEN 端口、打开的文件，或按服务名反查宿主进程。

</details>

## v0.14.0 按监听地址核对持有者

服务绑定失败时，`ownx 8080` 先列本机可见的监听进程。沿用下节 `lsof` 按记录和按进程分列的取舍，用 `-v` 查看逐行地址。只看 PID 汇总无法判断哪个地址对应哪个进程。`ownx --explain port 8080` 在标准错误按地址列出持有者，IPv6 用方括号包住地址。默认表、静默 PID 流、原有 JSON 结果和退出码保持不变。查询只复用同一份快照，不试连、重绑、释放端口或修改权限。

- 验收时让两个进程分别在 `127.0.0.1` 和 `::1` 监听同一端口，以各自的 `getsockname()` 和 PID 核对地址归属。共享一个监听套接字时，同一组可有多个 PID。按已显示的地址分组，不能推断独立套接字数、双栈通配地址的覆盖范围或原操作的失败原因。
- 仅 TCP 端口查询取得有效观察且请求 `--explain` 时，[证据对象](../schemas/ownx-output.schema.json)增加 `bindings` 数组。端口固定，按 `family`（`ipv4` 在前）、`address` 文本升序排列。每项含 `family`、`address`、`port`、升序去重的 `confirmed_pids` 和可见未归属记录数 `unresolved`。同一 PID 可出现在不同地址组，汇总时仍只计一次。
- 未见监听返回 1，数组为空。若 `limited` 为真，只能说明可见部分没有记录。已见监听却全部未归属时返回 5，`result` 仍为 null，证据保留地址和未归属数。表不可读时无数组，汇总计数为 null。其他命令和单用 `--diagnostics` 不加地址分组。
- 文件查询以 Windows Restart Manager 的关联进程或 Linux 可见描述符为依据。让两个进程以允许共享读取的方式打开同一普通文件，可同时报告两名持有者。关闭原句柄后，按 PID 查询映射仍可能看到文件。`file`、`files` 和 `maps` 都不检查共享模式、文件锁或原操作的错误，未见关联进程不能排除其他占用。

## v0.13.0 TCP 监听记录与已确认进程号

同一进程在两个回环地址监听同一端口时，Linux 上 `lsof -nP -iTCP:8080 -sTCP:LISTEN`（4.99.4，替换实际端口）按监听记录列出两行，`lsof -t -iTCP:8080 -sTCP:LISTEN` 只列一次 PID。`ownx 8080` 和 `ownx port 8080` 同样区分记录数和进程数。只读本机可见的 TCP 监听，不探测连通性。

- 普通表保留每条监听，无法归属的 PID 显示为“未确认”，标准错误提示未归属条数。`-q` 只向标准输出写已确认的正 PID，按首次出现顺序去重。需要地址和记录数时改用 `-v` 或 JSON。
- JSON 保留全部成功结果行，`listeners[].pid` 原先的 0 改为 `null`，读取时应判断空值。证据中的 `confirmed_pids` 仍按数值升序排列，`unresolved` 保留未归属记录数。UDP、文件及其他子命令沿用各自的输出契约。
- 用 PID 依次为 7、7、3、未知的四条记录验收，普通表与 JSON 仍有四行，`-q` 依次只列 7、3，未归属数为 1。全部未知时不输出 PID，返回 5 且 `result=null`。可见范围内未发现监听时返回 1。

## v0.12.2 Linux 进程名与文本列

Linux 查询按 `/proc/<pid>/comm` 的实际字节读取名字，和 Pidofx、Proctree 一样只去掉内核附加的一个 LF。对持有回环监听套接字的测试进程设置名字 `job` 后追加 CR、LF，读取 comm 时末尾是 CR、LF、LF。用 `ownx --json port <端口>` 查询时，解析出的 `name` 仍然以 CR、LF 结尾。

显示 PID 及进程名的文本表沿用映射路径的单行转义规则，反斜杠写作 `\\`，制表符、CR、LF 分别显示为 `\x09`、`\x0d`、`\x0a`，其余控制字符按同一规则转义。按名字做精确匹配的脚本应读取 JSON 的 `name`。合法 UTF-8 原样保留，非法字节沿用 JSON 编码器的替换规则。静默模式仍只打印 PID。

## v0.12.1 Linux 端口查询按需查找持有者

Linux 先读取 TCP 或 UDP 表。没有匹配记录时，不再遍历进程的文件描述符。仍保留端口表本身的读取限制，关键表不可读时返回 5。存在匹配时，只保存候选套接字的 inode 和持有者，继续扫描全部可见进程，以保留共享套接字的多个持有者和未知归属记录。

本机练习可在空闲的回环端口对照 `ss -ltn 'sport = :8080'` 和 `ownx --explain port 8080`，用实际空闲端口替换 8080。前者查不到记录时只显示表头并返回 0。Ownx 要回答是否发现监听者，未命中仍返回 1 和 `no_listener`，UDP 未命中仍返回 1 和 `no_holder`。输出字段和顺序保持不变。

## v0.12.0 解释资源归属证据

用 `ownx --explain port 8080` 了解端口归属的判断依据。对照已有 Windows IP Helper 表和 Linux procfs 采集实现，同一进程可监听多个地址，共享套接字也可能对应多个进程。显示可见记录数、已确认进程号和无法归属的记录数，避免把监听记录数当成独立持有者数。使用现有快照，不新增系统调用去查资源，不探测端口，不操作进程或服务。

- 九类查询都接受 `--explain`，可放在查询前后，包含 `--diagnostics` 的信息，也可与其同用。人类轨保留原 stdout，向 stderr 增加依据、数量和限制，`-q` 抑制说明。机器轨将依据写入 `diagnostics.evidence`，`-q` 不删机器字段。没有请求说明时，默认与原诊断字段形状保持。帮助、补全、参数解析错误不附加证据，`--` 后的同名路径仍是路径。退出码、旧错误码、空模型和 `visibility` 沿用原约定。
- [输出 Schema](../schemas/ownx-output.schema.json) 中的 `matches` 为本次可见匹配记录数，按各命令原排序、去重或展开后的行计数。`confirmed_pids` 是按数值升序去重的非零 PID 数组。只有确有匹配记录才列入目标 PID。`unresolved` 为已见但无法确认持有者的行数，排除不可见的行。即便所有持有者未知而退出 5，仍保留这组计数，旧 `result` 仍为 null。部分可见时只统计已见记录，未命中时为 0、[]、0。读取失败、输入无效、目标不存在等无法取得有效记录的情形三者均为 null。
- `source` 指明形成证据的系统接口，缺少有效观察时为 null。`explanation` 以中文说明如何关联资源和进程，结合观察状态与主要原因解释无法确认的情况。`limitation` 指明仍无法推断的内容。脚本判断请使用 `observation`、`limited`、`reason` 及计数，中文文案不作为稳定枚举。

| 查询 | Linux 依据 | Windows 依据 | 不能据此推断 |
|---|---|---|---|
| port、udp、pid、socket | `proc_net_fd`，套接字 inode 与可见文件描述符 | `ip_helper`，本机端点表中的 PID | 所有命名空间、网络连通性或独占 |
| file | `proc_fd`，设备号与 inode | `restart_manager`，系统列出的关联进程 | 存在排他锁或删除必定失败 |
| dll | `proc_exe_maps`，映像和映射名 | `process_modules`，模块名 | 模块代码正在执行或路径相同 |
| files | `proc_fd`，目标 PID 的绝对路径 | `disk_handles`，磁盘句柄的最终路径 | 已关闭句柄的映射也会列入 |
| maps | `proc_maps`，文件映射范围 | `virtual_query`，文件映射范围 | 常驻内存量或文件仍打开 |
| service | `systemd` 的 MainPID | `scm` 的服务进程号 | 包含全部子进程或该进程独占服务 |

验收包括自建回环监听的命中和关闭后未见、重复 PID、部分和全部无法归属、查询失败、原诊断兼容、输出分流、帮助和静态补全。沿用原生双平台和 Linux 检测器门禁。

## v0.11.0 只读可见性诊断

端口、文件、模块和进程等查询遇到读取限制时，脚本需要分清已经确认的结果、可见范围内没有命中，以及因访问受限而无法确认。沿用各平台已有表和 API，不提升权限、不扩大采集范围、不额外读取资源或发起网络连接。与现有 Linux file 的 `visibility` 信号一致，检测不到限制不代表看到全部进程。

- 所有查询支持显式 `--diagnostics`，可放在子命令前后。默认输出不变。普通人读向 stderr 增加可见性说明，不在 stdout 追加标题。`-q` 抑制说明，保留原有错误。机器轨仅按请求在 envelope 顶层加 `diagnostics`，包括 result 为 null 的查询错误。原 result、error.code、退出码以及 Linux file 的 `visibility` 均保留。参数解析失败、帮助、版本、补全不产生查询诊断。
- 示意 `{"observation":"observed","scope":"tcp_listeners","limited":true,"reason":"owner_unknown"}`。这里已找到可归属的监听者，仍有条目无法确认进程。原值为 0 的占位 PID 不算已确认持有者。缺权限、快照变动、接口覆盖范围与不可见进程都可能影响观察。
- `observation` 为 `observed` 表示已有已确认结果，为 `not_observed` 表示在可见范围内未命中，为 `unknown` 表示受限且没有可确证结果，或因输入、平台、读取等错误无法作答。后两者均不能证明全机不存在。命中同时受限仍成功 0，受限未命中仍沿用各命令 1 的错误码，关键数据不可读仍为原来的 1 或 5。诊断不把这些情况改写成成功。
- `scope` 按 port（含平坦入口）、udp、file、dll、pid、socket、files、maps、service 分别为 `tcp_listeners`、`udp_bindings`、`file_holders`、`module_holders`、`process_listeners`、`process_sockets`、`open_files`、`file_mappings`、`service_main`。原平台限制继续适用。Linux 当前命名空间和目标命名空间可能不同，Windows 文件占用只覆盖 Restart Manager 返回的结果，服务只查主进程。
- `limited` 表示已检测到观察限制。主要原因 `reason` 使用 `visible_scope` 表示未发现额外限制，`partial_read` 表示部分读取失败，`permission_denied` 沿用权限错误或实际访问拒绝，`module_timeout` 表示单进程模块枚举超时，`owner_unknown` 表示拿到了资源记录但无法确认全部持有者。关键错误沿用原错误码。缺失目标和非法输入不当作权限问题。只报告主要原因，不列不可读进程清单。
- Linux file 复用原有受限标记，进程消失与权限拒绝分开处理。模块查询保留可见结果并记录访问跳过或超时。Windows 模块枚举保持 200 ms 单进程预算和工作线程句柄所有权，不等待超时线程返回。快照非原子，无法检测被系统完全隐藏的条目。
- 对照本机已有 `/proc` 读取与 Windows 模块枚举实现。已见与未见按现有结果判断，读取失败和超时独立传递，避免由空列表推断完整性。保留 v0.10.4 的成功、失败与部分可见回归。

### 三种 Shell 的静态补全

`ownx --completion bash`、`ownx --completion zsh`、`ownx --completion pwsh` 各自仅输出 UTF-8 脚本，可用等号传值。管理选项须单独使用，缺值、无效值、重复或与查询及其他选项混用均回复中文 stderr、空 stdout、退出 2。写出失败按 0.10.1 处理。`--` 后保留字面路径语义。脚本只提供固定命令、选项和 Shell 名，不运行 ownx 或输入的表达式，不查真实进程、端口、路径或服务。`--` 后不提供本工具候选，不改变用户配置。

新增本机临时监听、无命中、可见和受限并存、关键错误、诊断分流和脚本生成回归。通过 `xutils-cpp/tests/ownx/completion.py` 让 Bash、Zsh、PowerShell 实际载入产物脚本，核对补全候选和不执行哨兵。无新产品依赖，不改发行配置。

## v0.10.4 日常用法

先按本机 TCP 端口查监听者，区分监听、连通性和权限受限的文件占用查询。根帮助先列准备步骤和示例，再列完整选项。人类轨对未知选项指出具体参数，JSON 保留原有解析消息。沿用原有选项、数据布局、JSON 字段及退出码。

## 1. 一句话定位

ownx 查询**谁在监听**用户指定的 TCP 端口、**谁占用**用户指定的 UDP 端口、**谁占用**用户指定的文件、**哪些进程加载了**用户指定的模块、**某进程正在 LISTEN 的 TCP 端口**、**某进程可见的 TCP/UDP 端点与 TCP 状态**、**某进程当前打开的文件和目录**、**某进程的文件映射区域**，或**某服务对应的主进程**（Windows SCM，或 Linux systemd 的 MainPID）；**只读，不杀进程、不释放句柄、不发起连接、不停服务**。

历史阶段判断（2026-11-08）：v0.9.0 在 v0.8.0 基线上增加 `ownx files <pid>`，只读列出该进程当前打开的文件和目录。这是「完整资源查询」里的一步，不是释放、不是杀进程。合入 master 并以本地附注标签 `ownx-v0.9.0` 标记后即完成本版；此处不代表重新验证远端 Release。只读查询与未来可能的释放操作须分别设计、分别授权，不能从长期愿景推导出杀进程、关句柄或启停服务的权限。

v0.10.3 的兼容规则如下。CLI11 解析出错时，人类轨在 stderr 说明参数错误并引导查看 `ownx --help`，保留原始错因。JSON 轨沿用原消息和 usage_error。Windows 正常退出（包括解析失败）在刷新输出后恢复本次切换的控制台代码页。Linux 文件查询只报告可见范围内的结论，规则见 §2.3。v0.10.2：兼容补丁整理帮助层次和有效查询示例，保留 v0.10.1 输出失败修复；maps 能力保持 v0.10.0 契约。v0.10.0：在既有查询上新增 `maps <pid>`，完整命令、模型、错误与平台边界见 §11。下述 v0.9.0 分期记录保留为历史；本版不改变旧命令的定义。

当前版本边界：

- 只做「读本机 TCP 监听表 / 读本机 UDP 占用表 / 读文件占用者 / 读已加载模块 / 按 PID 过滤 TCP LISTEN 行 / 按 PID 读取其可见 TCP/UDP 端点 / 按 PID 列出其当前打开的文件和目录 / 按 PID 查询文件映射区域 / 只读查询 Windows SCM 或 Linux systemd 服务的主进程」，不做 kill / 关闭其它进程的句柄 / 启停服务 / 写 cgroup / 展开 cgroup 内全部进程 / TCP connect / UDP connect / 端口扫描。`files` 复制到本进程的句柄只在本进程关闭。
- 网络表、进程表、文件句柄、模块列表、SCM 是 **I/O**，不是纯函数。
- 与 portcheck 分工：portcheck 探「现在通不通」；ownx 答「谁在听 / 这进程在听什么 / 这服务落在哪个进程」。UDP 可连接性是 portcheck `--udp`；ownx `udp` 只读本机表。
- 与 pidofx 分工：pidofx 按名列出 PID；ownx 按端口、文件、模块或服务反查占用者，或按 PID 列出其 LISTEN 端口。禁止把 `--port` 塞进 pidofx。不改 pidofx / proctree / portcheck。

## 2. 命令面

```
ownx <port> [options]
ownx port <port> [options]
ownx udp <port> [options]
ownx file <path> [options]
ownx dll <name> [options]
ownx pid <pid> [options]
ownx socket <pid> [options]
ownx files <pid> [options]
ownx maps <pid> [options]
ownx service <name> [options]
```

入口形态论证（conventions §1.1）：v0.1 只有一个核心动作，故采用平坦式 `ownx <port>`。v0.2 增加文件占用查询；v0.3 再增加模块加载查询；v0.4 增加按 PID 反查监听端口；v0.5 增加按服务名反查宿主进程；v0.6 增加按 UDP 端口反查占用进程；v0.7 增加按 PID 查看 TCP/UDP 端点；v0.9 增加按 PID 列出打开的文件和目录；v0.10 增加按 PID 查询文件映射区域。为保持兼容：平坦式 `ownx <port>` **继续可用且只查 TCP LISTEN**；`ownx port <port>` 是同一动作的别名，JSON `command` 仍为 `ownx`，result schema 不变。`ownx udp <port>` JSON `command` 为 `udp`。`ownx file <path>` JSON `command` 为 `file`。`ownx dll <name>` JSON `command` 为 `dll`。`ownx pid <pid>` JSON `command` 为 `pid`。`ownx socket <pid>` JSON `command` 为 `socket`。`ownx files <pid>` JSON `command` 为 `files`。`ownx maps <pid>` JSON `command` 为 `maps`。`ownx service <name>` JSON `command` 为 `service`。不提供 `--port` flag，也不为 `socket` 或 `files` 增加过滤 flag。

`file` 与 `files` 的区别：`ownx file <path>` 从路径出发，找出占用它的进程；路径不存在是 **4**，存在但无人占用是 **1** `no_holder`。`ownx files <pid>` 从进程出发，列出它当前打开的文件和目录；PID 非法（含 `0`）是 **3** `invalid_input`，进程不存在是 **4** `not_found`，进程存在但没有可列出的文件是 **1** `no_file`。把 PID 传给 `file`，或把路径传给 `files`，都不会互相解释：`files` 只接受与 `pid` / `socket` 相同的 PID 文法。误把 `files` 的参数写成路径（含非数字）→ **3**；缺少 PID 或多余参数 → **2**。

### 2.0 版本分期

<details>
<summary>展开历次版本的能力与兼容差异</summary>

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 平坦式 `ownx <port>`；只查 TCP LISTEN；Windows `GetExtendedTcpTable` + Linux `/proc/net/tcp`+inode；双轨 | 最小可用集 |
| v0.2（已发布） | `ownx port <port>` 别名（同数据模型）；`ownx file <path>`（Win Restart Manager / Linux `/proc/<pid>/fd` readlink） | 已实现、合入 master 并以 `ownx-v0.2.0` 打标签发布（本版不覆盖） |
| v0.3（已发布） | `ownx dll <name>`：列出加载了该模块的进程（Win `EnumProcessModules` / Linux `/proc/<pid>/maps` 或 exe） | 已实现、合入 master 并以 `ownx-v0.3.0` 打标签发布（本版不覆盖） |
| v0.4（已发布） | `ownx pid <pid>`：列出该进程正在 LISTEN 的 TCP 端口（`port` + `proto=tcp`） | 已实现、合入 master 并以 `ownx-v0.4.0` 打标签发布（本版不覆盖） |
| v0.5（已发布） | `ownx service <name>`：查出该服务对应的进程（`pid` + `name`）；Windows SCM 只读；Linux 退出 3 | 已实现、合入 master 并以 `ownx-v0.5.0` 打标签发布（本版不覆盖） |
| v0.6（已发布） | `ownx udp <port>`：列出占用该 UDP 端口的进程（`pid` + `name` + `proto=udp`）；只读本机表 | 已实现、合入 master 并以 `ownx-v0.6.0` 打标签发布（本版不覆盖） |
| v0.6.1（已发布） | 无新 flag | 只修复 Windows `ownx dll` 超时后延迟完成的进程 HANDLE 回收；已合入并以 `ownx-v0.6.1` 打标签（本版不覆盖、不回退） |
| v0.6.2（已发布） | 无新 flag | Linux TCP 端口查询对共享监听 socket 的每个持有进程各出一条记录；envelope `version` 为 `0.6.2` |
| v0.7.0（已发布） | `socket <pid>` | 按进程查看 TCP/UDP 端点与 TCP 状态；Linux UDP 端口查询展开共享 socket 的全部可见持有 PID。已合入并以 `ownx-v0.7.0` 打标签（本版不覆盖） |
| v0.8.0（已发布） | Linux `ownx service` | systemd service 单元的 MainPID 与 `/proc/<pid>/comm`。Windows SCM 不变。未检测到 systemd 或 macOS 仍为退出码 3。envelope `version` 为 `0.8.0` |
| v0.9.0（已发布） | `files <pid>` | 列出该进程当前打开的文件和目录（路径 + `file`/`directory`）。Linux 另带 `fd`，Windows 另带十六进制 `handle`。不加过滤 flag。envelope `version` 为 `0.9.0` |
| v0.10.0（已发布） | `maps <pid>` | 独立查询文件映射路径、虚拟地址区间与区域字节数；原文件句柄关闭后仍可见；完整契约见 §11，envelope `version` 为 `0.10.0` |
| v0.10.1（已发布） | 无新 flag | 成功查询、帮助和版本在标准输出或诊断流写入/刷新失败时退出 1；既有非零业务退出码不变 |
| **v0.10.3** | Linux 文件查询 | 保留已确认的持有者，标注读取受限及尚不能确认的占用 |
| v0.10.2 | 帮助与有效查询示例 | 按资源/进程分组，详细契约就近到已有子命令，根帮助提供自建监听与当前进程成功示例；命令与结果契约不变 |
| 后续候选（未批准） | explain / release、macOS 真实现 | 见 §10；其中 maps 已由 §11 升格交付 |

</details>

v0.6 兼容：不加 `udp` 时，`ownx <port>` / `ownx port` / `ownx file` / `ownx dll` / `ownx pid` / `ownx service` 的人类轨、JSON `command`（端口仍为 `ownx`，file 为 `file`，dll 为 `dll`，pid 为 `pid`，service 为 `service`）、result schema 与退出码语义与 v0.5 一致（除当时 envelope `version` 升为 `0.6.0`）。保留 v0.1 / v0.2 / v0.3 / v0.4 / v0.5 测试。

v0.6.1 兼容：命令面、退出码、跳过语义与 JSON 字段形状与 v0.6.0 相同（envelope `version` 升为 `0.6.1`）。单 PID 模块枚举仍约 200ms 超时后跳过该 pid。补丁只让超时后稍后结束的 worker 在发布完成状态前关闭一次查询句柄；永久阻塞不提前关闭。不覆盖 `ownx-v0.6.0`。

v0.6.2 兼容：命令面、退出码与 JSON 字段形状与 v0.6.1 相同（envelope `version` 升为 `0.6.2`）。Windows、UDP、file、dll、pid、service 的结果口径不变。Linux TCP 端口查询在多个进程共享同一监听 socket inode 时，`listeners` 包含这些去重后的进程，不再只保留扫描中遇到的第一个 PID。v0.6.1 句柄回收语义仍然有效。不覆盖 `ownx-v0.6.1`。

v0.7.0 兼容：既有 `ownx <port>` / `port` / `udp` / `file` / `dll` / `pid` / `service` 的人类轨、JSON `command` 与 result schema 保持不变（envelope `version` 升为 `0.7.0`）。`ownx pid` 仍只输出 TCP LISTEN。新增 `socket` 不改变这些命令的退出码。Linux `udp` 在同一 inode 被多个进程持有时，holders 包含这些去重后的 PID；这是对 v0.6.2 只保留第一个 PID 的扩展，不追认旧版违约。不覆盖 `ownx-v0.6.2`。

v0.8.0 兼容：既有 `ownx <port>` / `port` / `udp` / `file` / `dll` / `pid` / `socket` 的人类轨、JSON `command` 与 result schema 不变（envelope `version` 升为 `0.8.0`）。Windows `ownx service` 的 SCM 口径、退出码与 §4.6 字段不变，也不套用 systemd 后缀规则。Linux `ownx service` 从一律退出 3 改为查询 systemd MainPID：单元不存在为 **4** `not_found`，未运行或 `MainPID=0` 为 **1** `not_running`，有主进程为 **0**；未检测到 systemd、`systemctl` 不可执行或总线不可用仍为 **3** `unsupported_platform`。macOS 的 service 仍为 **3** `unsupported_platform`。不覆盖 `ownx-v0.7.0`。

v0.9.0 兼容：既有 `ownx <port>` / `port` / `udp` / `file` / `dll` / `pid` / `socket` / `service` 的人类轨、JSON `command`、result schema 与退出码不变（envelope `version` 升为 `0.9.0`）。新增 `files` 不改变这些命令的字段。`no_file` 只用于 `files`，不得复用 `no_holder`。不覆盖 `ownx-v0.8.0`。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--explain` | 包含可见性诊断，另说明观测依据、已确认进程号和局限 |
| `--diagnostics` | 按文首规则报告本次查询的可见范围与受限原因 |
| `--completion <shell>` | 独立生成 Bash、Zsh、PowerShell 的静态补全脚本 |
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `QueryResult` |
| `-q, --quiet` | TCP 端口只列已确认的正 PID，按首次出现顺序去重。UDP / file / dll / service 一行一个 PID。`pid` 查询一行一个端口号。`socket` 查询为 `proto<TAB>local`。`files` 与 `maps` 查询每区域或记录一行一个路径，`maps` 允许重复。JSON 不受 `-q` 影响。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：TCP 端口与 UDP 查询人类轨每行 `pid<TAB>name<TAB>address`。`pid` 查询每行 `port<TAB>tcp<TAB>address`。`socket` 查询在默认行尾加 `family`（见 §2.11）。`files` 查询在默认行尾加 `fd` 或 `handle`（见 §2.12）。文件 / dll / service 查询无 bind 地址，`-v` 行仍为 `pid<TAB>name`。可叠加 `-vv`：stderr 追加 `listener_count=<n> platform=<...>`、`holder_count=<n> platform=<...>`（file / dll / udp）、`pid=<n> platform=<...>`（service）、`socket` 的 `pid=<n> platform=<...> socket_count=<n>`，或 `files` 的 `pid=<n> platform=<...> file_count=<n>`。stdout 结果轨不受 `-vv` 影响 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅点缀默认/`-v` 行的 `name`，`pid` / `socket` 查询的 `proto`，或 `files` 查询的 `kind`，无色时仍打印该字段，信息不丢失 |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `ownx 0.14.0` |

`maps` 的 `-v/-vv` 仅向 stderr 追加诊断，quiet 优先；人类轨可为地址区间点缀颜色，且新路径文本安全转义。其余命令沿用上表口径。

**不提供 `--dry-run`**：ownx 是只读工具，无任何修改系统状态的操作，故 `--dry-run` 无意义、不实现。

### 2.2 端口查询：`ownx <port>` 与 `ownx port <port>`

| 项 | 说明 |
|----|------|
| `<port>` | 恰好一个十进制整数，范围 **1–65535** |

规则：

- 无位置参数或多余位置参数 → 退出码 **2**（`usage_error`）。`ownx port` 缺少端口同此。
- 非纯十进制数字、含 `+`/`-`、含范围（`80-90`）、值为 `0` 或 `>65535` → 退出码 **3**（`invalid_input`），发生在读表之前。
- 至少一监听者（含已解析到 pid 的行） → **0**。
- 表中无该端口的 LISTEN 行 → **1**（`no_listener`，操作已执行结果为否）。
- 不提供 `--port` flag；不把 `-` 当作 stdin。
- 只统计 **LISTEN**，不含 ESTABLISHED / TIME_WAIT。
- 同一端口号同时查 IPv4 与 IPv6。
- `ownx <port>` 与 `ownx port <port>` **同一数据模型**：人类轨相同；JSON `command` 恒为 `ownx`；`result` 仍为 §4.2 端口 schema。不得因走了 `port` 别名而改字段名或把 `command` 改成 `port`。
- Linux：同一 LISTEN socket inode 被多个进程持有时（例如 fork 继承监听 fd），每个去重后的 PID 各一条记录，再按 pid / family / address 排序去重。Windows 仍按 `GetExtendedTcpTable` 的 owning PID，不在此展开。

### 2.3 文件查询：`ownx file <path>`

| 项 | 说明 |
|----|------|
| `<path>` | 恰好一个路径。Windows 同时接受 `/` 与 `\`（conventions §4） |

规则：

- 缺少路径或多余位置参数 → 退出码 **2**（`usage_error`）。
- 路径所指文件/目录不存在 → 退出码 **4**（`not_found`），发生在枚举占用者之前。
- 路径存在，在可见范围内未找到持有者 → 退出码 **1**（`no_holder`）。**禁止**复用 `no_listener`。
- 至少一占用者（已解析到 pid） → **0**。
- 无法 stat/读占用信息（权限） → **5**（`permission_denied`）。
- 只读：不杀进程、不 `RmShutdown`、不关闭句柄、不发送信号。
- 不扫 DLL 映射、服务、PID 反向资源列表。目录若存在则按该路径本身查询占用（不递归「为何删不掉」；那是 `explain`，§10）。
- JSON `command` 为 `file`。

#### Linux 文件查询的可见范围

只检查当前进程命名空间和权限下可见的 [proc 文件描述符](https://man7.org/linux/man-pages/man5/proc_pid_fd.5.html)。快照不是原子操作，进程可能退出、关闭文件，系统也可能隐藏整个进程。未找到可见持有者不能证明文件可安全删除。

- 逐个进程读取 fd 目录、目录项、链接或文件身份时，遇到权限不足或其他读取失败，继续查其余可读项。已消失的进程或 fd（ENOENT、ESRCH）按快照变化跳过。已确认占用的 PID 保留，即使名称取不到也不伪造名称。
- 能确认持有者时保持成功 0。已探测到读取限制时，人类轨向 stderr 提示结果可能不全，`-q` 保持只输出 PID。未命中仍为 1/no_holder，消息说明可见范围，检测到限制时明确说明其余占用未知。
- 这两种受限结果的 JSON 顶层都附加 `"visibility": "limited"`，原 result、error 和退出码形状保持。其余结果不加该字段。字段缺席只表示此次未检测到上述限制，不能据此推断看到了系统全部进程。
- 目标路径及 /proc 根目录为关键数据。目标缺失 4，权限不足或无法打开 /proc 为 5，根目录遍历中断为 1/io_error（权限失败为 5）。若没有任何可检查的进程且遍历受限，按权限或 I/O 失败，不给 no_holder。Windows 保留原查询语义。
- 验收覆盖合成 proc、普通用户无法查看的自建持有进程、可见和不可见持有者共存、目标权限失败、quiet 与 JSON，以及双平台完整 C++ 门禁。不扩展到文件映射、进程控制或其他命令。

### 2.4 模块查询：`ownx dll <name>`

| 项 | 说明 |
|----|------|
| `<name>` | 恰好一个模块名。可以是文件名（`ntdll.dll`、`libc.so.6`）或带路径的串；**匹配只取最后一段文件名** |

规则：

- 缺少模块名或多余位置参数 → 退出码 **2**（`usage_error`）。
- 模块名为空串或仅空白，或去掉路径后文件名为空（如 `/`、`\`） → 退出码 **3**（`invalid_input`），发生在枚举进程之前。
- **不**把「磁盘上有没有这个文件」当作前置条件：不存在的模块名只要无人加载即退出 **1**，**不**走退出码 4。
- 至少一进程加载了该模块（已解析到 pid） → **0**。
- 无人加载 → 退出码 **1**（`no_holder`）。**禁止**复用 `no_listener`。错误码与 file 同属「结果为否 / 无人持有」一类，消息区分「没有进程加载该模块」。
- 无法枚举进程或无法读取模块表（整次查询失败） → **5**（`permission_denied`）。个别进程 `OpenProcess` / 读 `/proc/<pid>/maps` 失败则跳过该 pid，不把整次查询打成 5。
- 匹配口径：只比较文件名，不要完整路径必须相等。`ownx dll ntdll.dll` 与 `ownx dll C:\Windows\System32\ntdll.dll` 等价。Windows 大小写**不敏感**；Linux 大小写**敏感**。
- 只读：不卸载模块、不杀进程、不 `FreeLibrary`。
- JSON `command` 为 `dll`。result 用 §4.4 模块 schema（`module` / `holders`），**不得**混入 `port` / `listeners` / `path`。

### 2.5 PID 查询：`ownx pid <pid>`

| 项 | 说明 |
|----|------|
| `<pid>` | 恰好一个十进制整数，范围 **1–4294967295**（`uint32`，不含 0） |

规则：

- 缺少 PID 或多余位置参数 → 退出码 **2**（`usage_error`）。
- 非纯十进制数字、含 `+`/`-`、值为 `0`、溢出 `uint32` → 退出码 **3**（`invalid_input`），发生在读进程快照之前。非法 pid **写死退出码 3**，不用 2。
- PID 不在本机**进程快照**中 → 退出码 **4**（`not_found`）。端口查询与 dll 查询不出现此码；file 的 4 仅表示路径不存在。
- 进程在快照中，但该 PID 没有任何 TCP LISTEN 行 → 退出码 **1**，`error.code` **写死** `no_listener`（与端口查询无人听同一码；消息区分「该进程没有监听 TCP 端口」）。**不要**改用 `no_holder`。
- 至少一条已解析的 TCP LISTEN 行 → **0**。
- 无法读取进程快照或 TCP 监听表（整次查询失败） → **5**（`permission_denied`）。Linux 上 `/proc/<pid>` 存在但无法打开其 `fd` 目录（`EACCES`）亦为 5。个别 inode 未能映射则跳过该行；若过滤后一条都没有，仍按零监听走 1。
- 只列出 **TCP LISTEN**（IPv4 + IPv6）。不含 UDP、不含 ESTABLISHED / TIME_WAIT，不列出该 pid 打开的全部文件、cwd、maps。
- 只读：不杀进程、不关闭套接字、不发送信号。
- JSON `command` 为 `pid`。result 用 §4.5 PID schema。每条监听记录必含 `port` 与 `proto`（恒为 `tcp`）；另始终带 `address` / `family`（与端口查询同源 I/O，供 `-v` 人类轨）。**不得**混入 `holders` / `path` / `module`，也不得复用端口查询 listeners 的 `pid`/`name` 字段。

### 2.6 服务查询：`ownx service <name>`

| 项 | 说明 |
|----|------|
| `<name>` | 恰好一个服务名。Windows 用 SCM **服务名**（如 `EventLog`、`RpcSs`），不是显示名，大小写不敏感。Linux 用 systemd **service** 单元：`foo` 与 `foo.service` 查的是同一个单元。JSON `result.service` **始终是用户原文**，不补、不删 `.service` |

规则：

- 缺少服务名或多余位置参数 → 退出码 **2**（`usage_error`）。
- 服务名为空串或仅空白 → 退出码 **3**（`invalid_input`），发生在打开 SCM 或调用 `systemctl` 之前。空名 **写死退出码 3**，不用 2。所有平台都先做这一步。
- **Linux 单元名**（纯函数 `normalize_systemd_unit`，在探测 systemd 之前）：含 `/`、含控制字符（字节 `< 0x20` 或 `0x7F`），或最后一个 `.` 之后是其它单元类型（`socket` / `device` / `mount` / `automount` / `swap` / `target` / `path` / `timer` / `slice` / `scope`，大小写敏感）→ 退出码 **3**（`invalid_input`）。`foo` 查询 `foo.service`；已经以 `.service` 结尾则原样作为单元名（`.` 前必须非空，故 `.service` 非法）。最后一个成分不是已知单元类型时（如 `foo.bar`、`foo.SERVICE`）视为服务名并追加 `.service`。`foo.socket.service` 的类型是 service，接受。不接受路径。Windows **不**套用这套后缀规则：SCM 仍按原文打开，名为 `foo.socket` 的服务不会被改判成非法输入。
- **macOS / 其它非 Windows 非 Linux**：空名之后，非空服务名一律退出码 **3**（`unsupported_platform`）。不做 `launchd`，也不把非法后缀单独报成 `invalid_input`。
- **Linux 且 `/run/systemd/system` 不存在**（`ENOENT`，与 `sd_booted()` 一致）→ 退出码 **3**（`unsupported_platform`），消息为「未检测到 systemd」。不读 `/proc` 编造 PID。`access` 返回 `EACCES` / `EPERM` → **5** `permission_denied`；其它 `access` 失败 → **1** `io_error`。
- **Linux 且 systemd 已启动**：执行

  `systemctl show --no-pager --property=LoadState,ActiveState,SubState,MainPID -- <unit>.service`

  `posix_spawnp` 搜索 `PATH` 并直接传 argv，**不**经 shell。子进程环境在继承当前环境的基础上设置 `LC_ALL=C` 与 `LANGUAGE=C`（GNU gettext 会用 `LANGUAGE` 盖过 `LC_ALL`，两边都设才能稳定得到英文诊断）。stdin 打开 `/dev/null`。stdout 与 stderr 各最多保留 64KiB，多出来的字节丢弃并视为查询失败。子进程 5 秒内未退出则 `SIGKILL` 后回收；这个内部截止对外是 `io_error`，**不**占用退出码 124。默认系统实例，不传 `--user`。
- `LoadState=not-found` → 退出码 **4**（`not_found`）。此时即使 `ActiveState=inactive` 且 `MainPID=0`，也不得写成 `not_running`。
- 四个属性齐全、`LoadState` 不是 `not-found`，但 `ActiveState` 不是 `active`，或 `MainPID=0` → 退出码 **1**，`error.code` **写死** `not_running`。与 Windows 同一 code。**禁止**复用 `no_listener` / `no_holder`。`SubState` 必须出现，但不参与这一分支（不因 `exited` / `running` 单独改码）。
- `ActiveState=active` 且 `MainPID≠0` → **0**。只输出这一条 MainPID。`name` 取 `/proc/<pid>/comm`（去掉末尾换行），与其它 Linux 查询同源。读不到 comm 则为空串，仍然成功。不展开该 cgroup 里的其它进程。
- `systemctl` 非零退出时才看 stderr：含 `Failed to connect to bus` 或 `not been booted with systemd` → 退出码 **3**（`unsupported_platform`），消息「systemd 总线不可用」。这条优先于权限，因此 `Failed to connect to bus: Permission denied` 仍是 3，不是 5。否则若含 `Access denied`、`Permission denied`、`AccessDenied`、`Interactive authentication required` 或 `Authentication required` → 退出码 **5**（`permission_denied`）。退出码为 0 时忽略 stderr，只解析 stdout。
- `posix_spawnp` 得到 `ENOENT` 或 `EACCES`（找不到或不能执行 `systemctl`）→ 退出码 **3**（`unsupported_platform`），消息「找不到可执行的 systemctl」。
- 其它查询失败：非零退出且对不上权限或总线、超时、输出超限、被信号杀死、缺 `LoadState` / `ActiveState` / `SubState` / `MainPID`、空值、行不是 `key=value`、`MainPID` 不是无符号十进制且放不进 `uint32` → 退出码 **1**，`error.code` **写死** `io_error`。**禁止**伪装成 `not_running`。未知的额外 `key=value` 忽略；同一键出现多次时以后者为准。
- Windows：服务在 SCM 中不存在（`ERROR_SERVICE_DOES_NOT_EXIST`）→ 退出码 **4**（`not_found`）。
- Windows：服务存在，但未运行或 `dwProcessId == 0` → 退出码 **1**，`error.code` **写死** `not_running`。
- Windows：服务存在且 `dwProcessId != 0` → **0**，输出该 PID 与 Toolhelp 进程名。
- Windows：无法打开 SCM / 打开服务 / `QueryServiceStatusEx`（`ERROR_ACCESS_DENIED` 等整次查询失败）→ **5**（`permission_denied`）。本机造不出退出码 5 则测试 skip 并注明。
- 只读：Windows 仅 `OpenSCManager(..., SC_MANAGER_CONNECT)`、`OpenService(..., SERVICE_QUERY_STATUS)`、`QueryServiceStatusEx(SC_STATUS_PROCESS_INFO)`。Linux 仅上述 `systemctl show`。不 `StartService` / `ControlService` / `ChangeServiceConfig` / `DeleteService`，不 `start` / `stop` / `restart` / `enable` / `disable`，不写 cgroup。
- 进程名：Windows 用 Toolhelp；Linux 用 `/proc/<pid>/comm`。都与本平台其它查询同口径。
- JSON `command` 为 `service`。result 用 §4.6 服务 schema。**不得**混入 `holders` / `listeners` / `port` / `path` / `module`。成功时恰好一条 pid。

### 2.7 UDP 查询：`ownx udp <port>`

| 项 | 说明 |
|----|------|
| `<port>` | 恰好一个十进制整数，范围 **1–65535**（与 TCP 端口查询同一 `parse_port`） |

规则：

- 缺少端口或多余位置参数 → 退出码 **2**（`usage_error`）。
- 非纯十进制数字、含 `+`/`-`、含范围（`80-90`）、值为 `0` 或 `>65535` → 退出码 **3**（`invalid_input`），发生在读表之前。非法 port **写死退出码 3**。
- 至少一占用者（含已解析到 pid 的行） → **0**。
- 表中无该端口的 UDP 行 → **1**，`error.code` **写死 `no_holder`**（消息区分「没有进程占用 UDP 端口 N」）。**禁止**复用 `no_listener`：该码只用于 TCP LISTEN（`ownx <port>` / `ownx pid`），TCP/UDP 不共用。
- 无法读取 UDP 表（整次查询失败） → **5**（`permission_denied`）。行在但全部 pid 无法解析 → **5**。Windows 退出码 5 若本机造不出则测试 skip 并注明。
- 同一端口号同时查 IPv4 与 IPv6。UDP 无 LISTEN 状态：凡本地端口匹配的绑定/占用行都入选（含已 `connect` 过的 UDP 套接字）。**禁止**对本机或远端做 UDP `connect` / 发包探测。
- 只读：不关闭套接字、不杀进程、不 `bind` 探测。
- JSON `command` 为 `udp`。result 用 §4.7 UDP schema。每条占用记录必含 `pid` / `name` / `proto`（恒为 `udp`）；另始终带 `address` / `family`（与 TCP 端口查询同源 I/O，供 `-v`）。**不得**混入 TCP `listeners` / `path` / `module` / `service`。
- **不是扫描器**：只查用户给出的那一个本机端口，不做端口范围 / 网段扫描。
- Linux 上同一 socket inode 被多个进程持有时，展开全部可见且去重后的 PID，再沿用 pid / family / address 排序。同一 PID 的重复 fd 不另起一行。这是对 v0.6.2「只取第一个 PID」的功能扩展，不追认旧版违约。

### 2.8 人类轨

默认一行一个结果。

TCP 端口 / UDP / file / dll / service 默认：`pid<TAB>name`，无表头。

```
1234	sqlservr.exe
```

TCP 端口查询中，部分记录无法归属时，PID 列显示“未确认”。`-q` 仅保留已确认的 PID，每个只列一次。UDP / file / dll / service 的 `-q` 仍按记录逐行输出 PID。

```
1234
```

`-v`（TCP 端口与 UDP 查询附 bind 地址）：

```
1234	sqlservr.exe	0.0.0.0
```

`pid` 查询默认：`port<TAB>tcp`

```
54321	tcp
```

`pid` 查询 `-q` 只印端口号：

```
54321
```

`pid` 查询 `-v` 再附 bind 地址：

```
54321	tcp	127.0.0.1
```

规则：

- TCP 端口：多监听者按 pid 升序，其次 `family`（ipv4 先于 ipv6），再按 `address` 字典序；同 pid+family+address 去重。
- UDP：多占用者按 pid 升序，其次 `family`（ipv4 先于 ipv6），再按 `address` 字典序；同 pid+family+address 去重。`proto` 恒为 `udp`，不参与排序键。
- 文件 / dll：多占用者按 pid 升序，其次 `name` 字典序；同 pid 去重。
- `pid` 查询：多监听行按 `port` 升序，其次 `family`（ipv4 先于 ipv6），再按 `address` 字典序；同 port+family+address 去重。`proto` 恒为 `tcp`，不参与排序键。
- `service` 查询：恰好一行（一个宿主 PID）。失败（退出码 2/3/4/5，以及未运行的 1）：人类轨不写 stdout；错误写 stderr。`--json` 仍输出 envelope。
- 不把颜色当作唯一信息。

### 2.9 stdin

不适用。v0.6 不从 stdin 读端口、路径、模块名、PID 或服务名列表。见 §6。

### 2.10 示例即契约（`--help` 内嵌，每条都有对应测试）

「无人听 / 无人占用 UDP」示例用端口 **1**（TCPMUX / 本机通常未占用）。「找到监听者 / 找到 UDP 占用者 / 找到占用者 / 找到加载者 / 该 PID 有 LISTEN / 该服务正在运行」路径由测试/smoke 本机 TCP listen、UDP bind（**禁止** connect）、打开临时文件、查询 `ntdll.dll` / 自身 `ownx.exe`、对本进程 PID 查询、或查询本机常见服务（如 `EventLog` / `RpcSs`）覆盖，不写入 `--help`（端口、临时路径、本机模块集合、PID 与服务 PID 不固定）。文件不存在示例用相对名 `__ownx_no_such_file__`（仓库根下不存在该文件）。无人加载模块示例用 `__ownx_no_such_dll__.dll`（不应被任何进程加载）。非法 PID 示例用 **0**（契约写死为 `invalid_input` / 退出码 3，与是否存在 Idle 进程无关）。服务不存在示例用 `__ownx_no_such_service__`（不应作为 SCM 服务名或 systemd service 单元存在）。Linux 上正在运行的单元由测试用 `systemctl list-units --type=service --state=running --no-legend --plain` 现选，不写入 `--help`。

示例 1 — 查询未监听端口：

```bash
ownx 1
# → stdout: 空
# → stderr: ownx: 可见范围内未见 TCP 端口 1 的监听记录
# → 退出码 1
```

示例 2 — JSON：

```bash
ownx --json 1
# → stdout: 单个 JSON envelope（§4.1），tool=ownx，command=ownx，ok=false，error.code=no_listener，result=null
# → 退出码 1
```

示例 3 — `port` 别名（与示例 1 同一数据模型）：

```bash
ownx port 1
# → 与 ownx 1 相同（stdout 空、stderr 无人听、退出码 1）
```

示例 4 — 文件不存在：

```bash
ownx file __ownx_no_such_file__
# → stdout: 空
# → stderr: ownx: 找不到文件 __ownx_no_such_file__
# → 退出码 4
```

示例 5 — 无人加载该模块：

```bash
ownx dll __ownx_no_such_dll__.dll
# → stdout: 空
# → stderr: ownx: 没有进程加载该模块
# → 退出码 1
```

示例 6 — dll JSON：

```bash
ownx --json dll __ownx_no_such_dll__.dll
# → stdout: 单个 JSON envelope，tool=ownx，command=dll，ok=false，error.code=no_holder（不得为 no_listener），result=null
# → 退出码 1
```

示例 7 — 非法 PID：

```bash
ownx pid 0
# → stdout: 空
# → stderr: ownx: PID 必须是 1–4294967295 的十进制整数
# → 退出码 3
```

示例 8 — pid JSON 非法输入：

```bash
ownx --json pid 0
# → stdout: 单个 JSON envelope，tool=ownx，command=pid，ok=false，error.code=invalid_input，result=null
# → 退出码 3
```

示例 9 — 服务不存在：

```bash
ownx service __ownx_no_such_service__
# → stdout: 空
# → Windows stderr: ownx: 找不到服务 __ownx_no_such_service__；退出码 4
# → Linux（已启动 systemd）stderr: ownx: 找不到服务 __ownx_no_such_service__；退出码 4
# → Linux（未检测到 systemd）stderr: ownx: 未检测到 systemd；退出码 3（unsupported_platform）
# → macOS stderr: 非目标平台；退出码 3（unsupported_platform）
```

示例 10 — service JSON：

```bash
ownx --json service __ownx_no_such_service__
# → stdout: 单个 JSON envelope，tool=ownx，command=service，ok=false，result=null
# → Windows / Linux（已启动 systemd）：error.code=not_found，退出码 4
# → Linux（未检测到 systemd）/ macOS：error.code=unsupported_platform，退出码 3
```

示例 11 — 查询未占用的 UDP 端口：

```bash
ownx udp 1
# → stdout: 空
# → stderr: ownx: 没有进程占用 UDP 端口 1
# → 退出码 1
```

示例 12 — UDP JSON：

```bash
ownx --json udp 1
# → stdout: 单个 JSON envelope，tool=ownx，command=udp，ok=false，error.code=no_holder（不得为 no_listener），result=null
# → 退出码 1
```

若本机确有进程监听 TCP 端口 1，示例 1–3 的退出码变为 0；若本机确有进程占用 UDP 端口 1，示例 11–12 的退出码变为 0。命令级测试对「无人听 / 无人占用 UDP」另选已确认空闲的端口兜底，`--help` 文本仍固定为上述命令字符串。

示例 13 — 非法 PID 的 socket 查询：

```bash
ownx socket 0
# → stdout: 空
# → stderr: ownx: PID 必须是 1–4294967295 的十进制整数
# → 退出码 3
```

示例 14 — socket JSON，且 `--json` 可在子命令之前：

```bash
ownx --json socket 0
# → stdout: 单个 JSON envelope，tool=ownx，command=socket，ok=false，error.code=invalid_input，result=null
# → 退出码 3
```

`ownx socket --json 0` 与示例 14 同 schema，`command` 仍为 `socket`。已识别 `socket` 后缺参、多参或未知选项退出 2，JSON `command=socket`。

示例 15 — 非法 PID 的 files 查询：

```bash
ownx files 0
# → stdout: 空
# → stderr: ownx: PID 必须是 1–4294967295 的十进制整数
# → 退出码 3
```

示例 16 — files JSON，且 `--json` 可在子命令之前：

```bash
ownx --json files 0
# → stdout: 单个 JSON envelope，tool=ownx，command=files，ok=false，error.code=invalid_input，result=null
# → 退出码 3
```

`ownx files --json 0` 与示例 16 同 schema，`command` 仍为 `files`。已识别 `files` 后缺参、多参或未知选项退出 2，JSON `command=files`。示例 15–16 用固定非法 PID，不依赖本机是否有打开的文件。正常路径（自建进程打开的临时文件与临时目录）由命令级测试覆盖，不写进 `--help`。

### 2.11 套接字查询：`ownx socket <pid>`

| 项 | 说明 |
|----|------|
| `<pid>` | 恰好一个十进制整数，范围 **1–4294967295**，与 `ownx pid` 同一 `parse_pid` |

规则：

- 继承全局 flag。不新增协议或状态过滤 flag。
- 缺少 PID、多余位置参数、未知选项 → 退出码 **2**（`usage_error`）。识别到 `socket` 之后，`--json` 在子命令前或后，用法错误的 `command` 都是 `socket`。
- 非纯十进制、含 `+`/`-`、值为 `0`、溢出 `uint32` → 退出码 **3**（`invalid_input`），发生在读表之前。
- 至少一条可见记录 → **0**。
- 进程存在，必要表与 fd 查询成功，但没有记录 → **1**（`no_socket`）。JSON `result` 保留空模型。
- 目标不存在，或查询中确认消失 → **4**（`not_found`），`result=null`。
- 必要读取被拒绝 → **5**（`permission_denied`），`result=null`。
- 其它必要读取、枚举或解析失败 → **1**（`io_error`），`result=null`。不得把部分失败伪装成空结果。
- macOS 与其它未实现平台 → **3**（`unsupported_platform`）。
- 旧 `ownx pid <pid>` 仍只查 TCP LISTEN，schema 与退出码不变。
- `socket_count` 是排序去重后的输出记录数，不声称等于内核 socket 对象数。
- 人类轨默认 `proto<TAB>local<TAB>remote<TAB>state`，无表头。`-v` 在行尾加 `family`。`-vv` 向 stderr 写 `pid=<n> platform=<...> socket_count=<n>`。`-q` 只印 `proto<TAB>local`，且优先于 `-v`。`--json` 优先，stderr 不夹带正常诊断。IPv6 端点带方括号；非零 scope 才显示 `%scope`；空端点或空状态显示 `-`。
- 只读：不关闭套接字、不杀进程、不切换网络命名空间、不发起连接。

### 2.12 打开的文件：`ownx files <pid>`

| 项 | 说明 |
|----|------|
| `<pid>` | 恰好一个十进制整数，范围 **1–4294967295**，与 `ownx pid` / `ownx socket` 同一 `parse_pid` |

规则：

- 继承全局 flag。不新增路径、类型或扩展名过滤 flag。
- 缺少 PID、多余位置参数、未知选项 → 退出码 **2**（`usage_error`）。识别到 `files` 之后，`--json` 在子命令前或后，用法错误的 `command` 都是 `files`。
- 非纯十进制、含 `+`/`-`、值为 `0`、溢出 `uint32` → 退出码 **3**（`invalid_input`），发生在打开进程或读 `/proc` 之前。非法 PID **写死退出码 3**，不用 2。这与把路径误传给 `files` 是同一条：路径含非数字，落到 3，不会被当成 `ownx file`。
- 至少一条可列出的文件或目录 → **0**。
- 进程存在，枚举成功，但没有可列出的文件或目录 → **1**，`error.code` **写死** `no_file`。JSON `result` 保留空模型（`files=[]`）。**禁止**复用 `no_holder`（那是 `ownx file` / `dll` / `udp` 的「无人持有」）。
- 进程不存在，或查询中确认消失 → **4**（`not_found`），`result=null`。
- 打开进程或枚举其句柄/fd 目录被拒绝 → **5**（`permission_denied`），`result=null`，**不返回已看到的部分结果**。
- 其它必要枚举失败 → **1**（`io_error`），`result=null`。不得把部分失败伪装成 `no_file`。
- macOS 与其它未实现平台 → **3**（`unsupported_platform`）。
- 同一路径的多个 fd / handle 各占一行，不按路径去重。排序：先 `path` 字节序升序，再按 `fd` 数值或 `handle` 数值升序（`handle` 的显示是十六进制字符串，比较的是数值，不是字符串字典序）。
- 人类轨无表头。默认 `path<TAB>kind`。`-q` 只印 `path`。`-v` 在行尾再加 Linux 的十进制 `fd` 或 Windows 的 `handle`。`-vv` 向 stderr 写 `pid=<n> platform=<...> file_count=<n>`（`file_count` 只出现在这条诊断里，不进 JSON）。`-q` 优先于 `-v`。`--json` 优先，stderr 不夹带正常诊断。
- `kind` 只有 `file` 与 `directory`。判定失败时记为 `file`。
- Linux 被删除但仍打开的路径：`deleted=true`，`path` 去掉末尾的 `" (deleted)"`。没有该情况时 JSON **不输出** `deleted` 字段，不写 `false`。人类轨不单列这一标记。
- 只读：不关闭、不修改其它进程的句柄或 fd。Windows 上 `DuplicateHandle` 得到的句柄只在本进程 `CloseHandle`。不 `RmShutdown`，不杀进程。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 ownx 触发场景，不改写 0–5/124 的含义。

| 退出码 | 含义 | ownx 触发场景 |
|--------|------|----------------|
| 0 | 成功 | 至少一个已解析到 pid 的 TCP 监听者、UDP 占用者、文件占用者、模块加载者，或该 PID 至少一条 TCP LISTEN 行，或该 PID 至少一条可见 TCP/UDP 记录，或该 PID 至少一条可列出的打开文件/目录，或该服务有宿主 PID |
| 1 | 一般性失败 / 结果为否 | 该 TCP 端口无 LISTEN 行（`no_listener`）；或该 UDP 端口无人占用 / 未查到可见的文件持有者 / 该模块无人加载（`no_holder`）；或该 PID 在快照中但零 TCP LISTEN（`no_listener`）；或该 PID 完整查询后无可见端点（`no_socket`）；或该 PID 存在但没有可列出的文件（`no_file`）；或 socket / files 必要读取或解析失败（`io_error`）；或该服务存在但未运行 / 无 PID（`not_running`）；或 Linux 服务查询失败且不能归入未运行、不存在、权限或平台（`io_error`，不得写成 `not_running`） |
| 2 | 用法错误 | 未知 flag、缺少端口/路径/模块名/PID/服务名、多余参数。已识别 `socket` 后的 JSON 用法错误 `command=socket`；已识别 `files` 后的 JSON 用法错误 `command=files` |
| 3 | 输入无效 | 端口非法（非数字、0、越界、范围，含 `ownx udp`）；模块名为空；PID 非法（非数字、0、溢出，含 `ownx socket` 与 `ownx files`）；服务名为空；Linux 非法 systemd 单元名（`invalid_input`）；macOS 等非目标平台；Linux 未检测到 systemd、`systemctl` 不可执行或总线不可用（`unsupported_platform`） |
| 4 | 资源不存在 | `ownx file` 路径不存在（`not_found`）；`ownx pid` / `ownx socket` / `ownx files` 的 PID 不在进程快照或查询中确认消失（`not_found`）；Windows SCM 或 Linux systemd `LoadState=not-found`（`not_found`）。TCP 端口查询、UDP 查询与 dll 查询不出现此码 |
| 5 | 权限不足 | 无法读取 TCP/UDP 表 / 文件占用信息 / 进程模块表 / 进程快照 / 套接字信息 / 该进程的文件句柄或 fd 目录 / SCM；或表中有 LISTEN/占用/加载行但全部 pid 无法解析；或 systemd D-Bus 拒绝访问；或无法访问 `/run/systemd/system`（`EACCES` / `EPERM`）。`files` 在权限不足时不返回部分结果 |
| 10-63 | 工具自定义 | 暂无占用（v0.6 不占用自定义段） |
| 124 | 超时 | 预留（v0.6 无超时控制，此码不会出现） |

v0.9 实际可能出现的退出码：**0、1、2、3、4、5**（本机 Windows 实跑覆盖端口 0/1/2/3、UDP 0/1/2/3、文件 0/1/4、dll 0/1/2/3、pid 0/1/2/3/4、socket 0/3/4、files 0/2/3/4、service 0/1/2/3/4；5 若无法构造则测试 skip 并注明。Linux 在 systemd 上覆盖 service 0/3/4，未运行由 show 文本的纯函数单测覆盖；没有 systemd 时 service 为 3。macOS 的 3 仅在该平台出现。服务查询的内部 5 秒截止对外是 `io_error` / 1，退出码 124 仍不会出现）。

报错策略：

- 用法/输入错误（2/3）发生在读表 / 打开进程句柄 / 打开 SCM / 调用 systemctl 之前，或平台不受支持时，`result=null`。
- 无人听（1，`no_listener`）/ 无人占用 UDP、文件或无人加载（1，`no_holder`）/ 服务未运行（1，`not_running`）/ 服务查询失败（1，`io_error`）/ 文件、PID 或服务不存在（4）：`result=null`。
- `no_socket` 与 `no_file`（1）保留空模型。`files` 的 `permission_denied` / `io_error` / `not_found` 仍是 `result=null`，不得夹带已收集的部分 `files`。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。端口查询（含 `ownx port` 别名）`command` 恒为 `ownx`。UDP 查询 `command` 为 `udp`。文件查询 `command` 为 `file`。模块查询 `command` 为 `dll`。PID 查询 `command` 为 `pid`。套接字查询 `command` 为 `socket`。打开文件查询 `command` 为 `files`。服务查询 `command` 为 `service`。

成功示例 — 端口（本机 bind 后查询，listeners 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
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
  "version": "0.14.0",
  "command": "ownx",
  "ok": false,
  "result": null,
  "error": { "code": "no_listener", "message": "可见范围内未见 TCP 端口 1 的监听记录" }
}
```

成功示例 — 文件（holders 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "file",
  "ok": true,
  "result": {
    "platform": "windows",
    "path": "C:\\temp\\held.txt",
    "holder_count": 1,
    "holders": [
      { "pid": 6240, "name": "ownx_tests.exe" }
    ]
  },
  "error": null
}
```

出错示例 — Linux 遍历受限且可见范围内未命中（退出码 1）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "file",
  "visibility": "limited",
  "ok": false,
  "result": null,
  "error": { "code": "no_holder", "message": "可见范围内未发现持有者，部分进程读取受限，无法排除其他占用" }
}
```

成功示例 — dll（holders 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "dll",
  "ok": true,
  "result": {
    "platform": "windows",
    "module": "ntdll.dll",
    "holder_count": 1,
    "holders": [
      { "pid": 6240, "name": "ownx.exe" }
    ]
  },
  "error": null
}
```

出错示例 — 无人加载（退出码 1）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "dll",
  "ok": false,
  "result": null,
  "error": { "code": "no_holder", "message": "没有进程加载该模块" }
}
```

成功示例 — pid（本机 bind 后按测试进程 PID 查询，listeners 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "pid",
  "ok": true,
  "result": {
    "platform": "windows",
    "pid": 6240,
    "name": "ownx_tests.exe",
    "listener_count": 1,
    "listeners": [
      { "port": 54321, "proto": "tcp", "address": "127.0.0.1", "family": "ipv4" }
    ]
  },
  "error": null
}
```

出错示例 — 进程在但零监听（退出码 1）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "pid",
  "ok": false,
  "result": null,
  "error": { "code": "no_listener", "message": "进程 6240 没有监听 TCP 端口" }
}
```

出错示例 — PID 不在快照（退出码 4）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "pid",
  "ok": false,
  "result": null,
  "error": { "code": "not_found", "message": "找不到进程 4294967294" }
}
```

成功示例 — service（本机查询正在运行的服务，PID 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "service",
  "ok": true,
  "result": {
    "platform": "windows",
    "service": "EventLog",
    "pid": 1234,
    "name": "svchost.exe"
  },
  "error": null
}
```

出错示例 — 服务不存在（退出码 4，Windows SCM；Linux systemd 的同码示例见下）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "service",
  "ok": false,
  "result": null,
  "error": { "code": "not_found", "message": "找不到服务 __ownx_no_such_service__" }
}
```

出错示例 — 服务存在但未运行（退出码 1，仅 Windows）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "service",
  "ok": false,
  "result": null,
  "error": { "code": "not_running", "message": "服务 Fax 未运行" }
}
```

成功示例 — Linux service（本机正在运行的单元，PID 已截断；`service` 是用户原文）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "service",
  "ok": true,
  "result": {
    "platform": "linux",
    "service": "systemd-journald",
    "pid": 123,
    "name": "systemd-journal"
  },
  "error": null
}
```

出错示例 — Linux 服务不存在（退出码 4，已启动 systemd）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "service",
  "ok": false,
  "result": null,
  "error": { "code": "not_found", "message": "找不到服务 __ownx_no_such_service__" }
}
```

成功示例 — UDP（本机 bind 后查询，holders 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "udp",
  "ok": true,
  "result": {
    "platform": "windows",
    "port": 54321,
    "holder_count": 1,
    "holders": [
      { "pid": 6240, "name": "ownx_tests.exe", "proto": "udp", "address": "127.0.0.1", "family": "ipv4" }
    ]
  },
  "error": null
}
```

出错示例 — 无人占用 UDP（退出码 1）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "udp",
  "ok": false,
  "result": null,
  "error": { "code": "no_holder", "message": "没有进程占用 UDP 端口 1" }
}
```

用法错误（退出码 2）：`result=null`，`error.code="usage_error"`。文件不存在、PID 不在快照、Windows SCM 服务不存在或 Linux `LoadState=not-found`（退出码 4）：`error.code="not_found"`。端口非法（含 `ownx udp`）、模块名为空、PID 非法、服务名为空、Linux 非法单元名（退出码 3）：`error.code="invalid_input"`。未检测到 systemd、`systemctl` 不可执行、总线不可用，以及 macOS（退出码 3）：`error.code="unsupported_platform"`。Linux 服务查询的其它失败（退出码 1）：`error.code="io_error"`。

### 4.2 result schema — 端口

顶层 `result`（端口查询成功时）。**相对 v0.1 字段不得改名、不得删除。** `ownx port` 走此 schema。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `port` | integer | 否 | 本次查询的端口（1–65535） |
| `listener_count` | integer | 否 | `listeners` 长度 |
| `listeners` | array | 否 | 监听者列表，已排序去重。Linux 共享监听 socket 时同一端口可有多条不同 pid 的记录 |

每个监听者字段**始终出现**：

| 字段 | 类型 | 说明 |
|------|------|------|
| `pid` | uint32 或 null | 已确认的正 PID。部分监听无法归属时，相应记录为 null。共享监听 socket 时，同一 address 可对应多个 PID |
| `name` | string | Windows Toolhelp `szExeFile` / Linux `comm`（去尾部换行）；解析失败则为空串 |
| `address` | string | 绑定地址：`0.0.0.0`、`127.0.0.1`、`::`、`::1` 等规范形式，不含端口 |
| `family` | string | `ipv4` 或 `ipv6` |

机器轨始终带 `name`/`address`/`family`；人类默认轨只印 pid 与 name，来自同一 `listeners`。序列化：非 ASCII 进程名原样 UTF-8，不 `\uXXXX` 转义。

### 4.3 result schema — 文件

顶层 `result`（`ownx file` 成功时）。**不得**混入 `port` / `listeners` / `module`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `path` | string | 否 | 本次查询的输入路径（原样进入 result） |
| `holder_count` | integer | 否 | `holders` 长度 |
| `holders` | array | 否 | 占用者列表，已按 pid / name 排序、按 pid 去重 |

每个占用者字段**始终出现**：

| 字段 | 类型 | 说明 |
|------|------|------|
| `pid` | uint32 | 非 null |
| `name` | string | 与端口查询同口径（Toolhelp / `comm`）；解析失败则为空串 |

### 4.4 result schema — 模块

顶层 `result`（`ownx dll` 成功时）。**不得**混入 `port` / `listeners` / `path`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `module` | string | 否 | 本次查询的输入模块名（原样进入 result） |
| `holder_count` | integer | 否 | `holders` 长度 |
| `holders` | array | 否 | 加载者列表，已按 pid / name 排序、按 pid 去重 |

每个加载者字段**始终出现**，口径与 §4.3 `holders` 相同（`pid` + `name`）。

### 4.5 result schema — PID

顶层 `result`（`ownx pid` 成功时）。**不得**混入 `holders` / `path` / `module`，也不得把端口查询 listeners 的 `pid`/`name` 塞进本列表。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `pid` | uint32 | 否 | 本次查询的 PID |
| `name` | string | 否 | 与端口查询同口径（Toolhelp / `comm`）；解析失败则为空串 |
| `listener_count` | integer | 否 | `listeners` 长度 |
| `listeners` | array | 否 | 该进程的 TCP LISTEN 行，已按 port / family / address 排序去重 |

每个监听字段**始终出现**：

| 字段 | 类型 | 说明 |
|------|------|------|
| `port` | integer | 本地监听端口（1–65535） |
| `proto` | string | 恒为 `tcp`（`ownx pid` 本版仍只列 TCP LISTEN；UDP 走 `ownx udp`） |
| `address` | string | 绑定地址，口径与 §4.2 相同 |
| `family` | string | `ipv4` 或 `ipv6` |

机器轨始终带 `proto`/`address`/`family`；人类默认轨只印 port 与 proto，来自同一 `listeners`。

### 4.6 result schema — 服务

顶层 `result`（`ownx service` 成功时）。**不得**混入 `holders` / `listeners` / `port` / `path` / `module`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `service` | string | 否 | 本次查询的输入服务名（原样进入 result；Linux 不把 `foo` 改写成 `foo.service`） |
| `pid` | uint32 | 否 | Windows 为 SCM `dwProcessId`；Linux 为 systemd `MainPID`。非 0 |
| `name` | string | 否 | 与本平台其它查询同口径（Windows Toolhelp `szExeFile`，Linux `/proc/<pid>/comm`）；解析失败则为空串 |

机器轨始终带 `pid`/`name`；人类默认轨印 pid 与 name，来自同一 result。

### 4.7 result schema — UDP

顶层 `result`（`ownx udp` 成功时）。**不得**混入 TCP `listeners` / `path` / `module` / `service`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `port` | integer | 否 | 本次查询的端口（1–65535） |
| `holder_count` | integer | 否 | `holders` 长度 |
| `holders` | array | 否 | 占用者列表，已按 pid / family / address 排序去重 |

每个占用者字段**始终出现**：

| 字段 | 类型 | 说明 |
|------|------|------|
| `pid` | uint32 | 非 null；Linux 若个别 inode 未映射则为 0（仅当至少另有已解析 pid 时出现在成功结果里） |
| `name` | string | 与 TCP 端口查询同口径（Toolhelp / `comm`）；解析失败则为空串 |
| `proto` | string | 恒为 `udp` |
| `address` | string | 绑定地址，口径与 §4.2 相同 |
| `family` | string | `ipv4` 或 `ipv6` |

机器轨始终带 `proto`/`address`/`family`；人类默认轨只印 pid 与 name，来自同一 `holders`。

### 4.7.1 result schema — socket

`command` 为 `socket`。成功与 `no_socket` 都使用下面的模型；`not_found` / `permission_denied` / `io_error` / 用法与输入错误的 `result` 为 null。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `pid` | uint32 | 否 | 查询的 PID |
| `name` | string | 否 | 与既有进程查询同口径；解析失败为空串 |
| `socket_count` | integer | 否 | `sockets` 长度，是输出记录数 |
| `sockets` | array | 否 | 已按 proto / family / local / remote / state 排序去重 |

每条记录固定含 `proto`（`tcp`/`udp`）、`family`（`ipv4`/`ipv6`）、`local`、`remote`、`state`。端点固定含 `address`、数值 `port`、`scope_id`。IPv4 的 `scope_id` 为 null。Windows IPv6 保存官方 scope（含 0）。Linux procfs 未提供则为 null。TCP LISTEN 的 `remote` 为 null。UDP 的 `remote` 与 `state` 为 null。

成功示例（端点已截断）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "socket",
  "ok": true,
  "result": {
    "platform": "windows",
    "pid": 6240,
    "name": "ownx_tests.exe",
    "socket_count": 1,
    "sockets": [
      {
        "proto": "tcp",
        "family": "ipv4",
        "local": { "address": "127.0.0.1", "port": 54321, "scope_id": null },
        "remote": null,
        "state": "LISTEN"
      }
    ]
  },
  "error": null
}
```

空结果示例（退出码 1，`no_socket`）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "socket",
  "ok": false,
  "result": {
    "platform": "linux",
    "pid": 4242,
    "name": "sleep",
    "socket_count": 0,
    "sockets": []
  },
  "error": { "code": "no_socket", "message": "进程 4242 没有可见的 TCP/UDP 端点" }
}
```

TCP 状态名为平台官方定义映射后的大写名称：`CLOSED`、`LISTEN`、`SYN_SENT`、`SYN_RECV`、`ESTABLISHED`、`FIN_WAIT_1`、`FIN_WAIT_2`、`CLOSE_WAIT`、`CLOSING`、`LAST_ACK`、`TIME_WAIT`，并保留 `DELETE_TCB` 与 `NEW_SYN_RECV`。未知原始值为 `UNKNOWN_<十进制>`。不得用另一平台的数值表解释。

### 4.7.2 result schema — files

`command` 为 `files`。成功与 `no_file` 都使用下面的模型；`not_found` / `permission_denied` / `io_error` / 用法与输入错误的 `result` 为 null。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `platform` | string | 否 | `windows` 或 `linux` |
| `pid` | uint32 | 否 | 查询的 PID |
| `name` | string | 否 | 与既有进程查询同口径；解析失败为空串 |
| `files` | array | 否 | 已按 `path`、再按 `fd` / `handle` 数值排序。同一路径的多个 fd / handle 各一行，不按路径去重 |

JSON **不**包含 `file_count`。`-vv` 的 `file_count` 等于 `files` 长度，只写 stderr。

每条记录固定含 `path`（string）与 `kind`（`file` 或 `directory`）。Linux 另含 `fd`（无符号整数），不输出 `handle`。Windows 另含 `handle`（小写十六进制字符串，带 `0x` 前缀，不补前导零；`0` 显示为 `0x0`），不输出 `fd`。Linux 上该 fd 指向已删除文件时另含 `deleted: true`，且 `path` 已去掉 `" (deleted)"` 后缀；未删除时不出现 `deleted` 键。

成功示例（条目已截断）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "files",
  "ok": true,
  "result": {
    "platform": "linux",
    "pid": 4242,
    "name": "ownx_tests",
    "files": [
      { "path": "/tmp/ownx-files.txt", "kind": "file", "fd": 7 },
      { "path": "/tmp/ownx-files-dir", "kind": "directory", "fd": 8 },
      { "path": "/tmp/gone.txt", "kind": "file", "fd": 9, "deleted": true }
    ]
  },
  "error": null
}
```

空结果示例（退出码 1，`no_file`）：

```json
{
  "tool": "ownx",
  "version": "0.14.0",
  "command": "files",
  "ok": false,
  "result": {
    "platform": "windows",
    "pid": 6240,
    "name": "ownx_tests.exe",
    "files": []
  },
  "error": { "code": "no_file", "message": "进程 6240 没有可列出的文件或目录" }
}
```

### 4.8 错误码（error.code）

`usage_error` · `invalid_input` · `unsupported_platform` · `no_listener` · `no_holder` · `no_socket` · `no_file` · `io_error` · `not_running` · `not_found` · `permission_denied`

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag、缺少端口/路径/模块名/PID/服务名、多余参数 |
| `invalid_input` | 3 | 端口非法（含 `ownx udp`）；模块名为空；PID 非法（非数字、0、溢出）；服务名为空；Linux 非法 systemd 单元名 |
| `unsupported_platform` | 3 | 非 Windows/Linux（含 macOS 上的全部查询，以及 macOS 的 `ownx service`）；Linux 未检测到 systemd、`systemctl` 不可执行或总线不可用 |
| `no_listener` | 1 | 该 TCP 端口无 LISTEN 行（端口查询）；或该 PID 在快照中但零 TCP LISTEN（pid 查询）。pid 查询不得写成 `no_holder`。`ownx udp` **不得**写成此码 |
| `no_holder` | 1 | 未查到可见的文件持有者（文件查询）、该模块无人加载（dll 查询）、或该 UDP 端口无人占用（`ownx udp`，**写死**）。不得写成 `no_listener`。service / socket / files 查询不得写成此码 |
| `no_socket` | 1 | 仅 `ownx socket`：进程存在且必要读取成功，但没有可见 TCP/UDP 记录。`result` 保留空模型（`socket_count=0`、`sockets=[]`）。不得写成 `no_listener` / `no_holder` |
| `no_file` | 1 | 仅 `ownx files`：进程存在且枚举成功，但没有可列出的文件或目录。`result` 保留空模型（`files=[]`）。不得写成 `no_holder` / `no_socket` / `no_listener` |
| `io_error` | 1 | Linux file 查询的进程目录遍历失败或无法检查任何进程（权限失败另归 5）。`ownx socket`：必要表读取、枚举或解析失败，且不是权限拒绝或目标消失。`ownx files`：必要枚举失败，且不是权限拒绝或目标消失。`result=null`。不得伪装成 `no_socket` / `no_file` 或部分结果。Linux `ownx service`：`systemctl` 超时、输出超限、非零退出且不是权限/总线、缺字段或 `MainPID` 非法。不得写成 `not_running` |
| `not_running` | 1 | 仅 `ownx service`：服务存在但未运行，或 Windows `dwProcessId==0`，或 Linux `ActiveState` 不是 `active` / `MainPID=0`。**写死**此码。查询失败不得借用此码 |
| `not_found` | 4 | `ownx file` 路径不存在；`ownx pid` / `ownx socket` / `ownx files` 的 PID 不在进程快照或查询中确认消失；Windows SCM 服务不存在；Linux systemd `LoadState=not-found` |
| `permission_denied` | 5 | 无法读取 TCP/UDP 表、文件占用信息、进程模块表、进程快照、该进程的文件句柄或 fd 目录、或 SCM，或全部 pid 无法解析；或 systemd D-Bus 拒绝访问；或无法访问 `/run/systemd/system`。`files` 不返回部分结果 |

## 5. 平台与编码规则

### 5.1 Windows

端口：

- 枚举：`GetExtendedTcpTable`，`TCP_TABLE_OWNER_PID_LISTENER`，分别查询 `AF_INET` 与 `AF_INET6`。
- 记录：`dwOwningPid`、本地地址、本地端口。**不**关闭套接字，不 `bind`/`connect` 探测。v0.6.2 不改本路径，不按 Linux inode 把一个 owning PID 展开成多个进程。
- 进程名：对表中出现的 PID 做一次 `CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)` 映射（复制 pidofx 约 20 行，**不**链接 `pidofx_core`）。不 `OpenProcess` 取完整路径。
- 地址：IPv4 用点分十进制；IPv6 用规范文本（不含方括号）。

文件：

- 先 `GetFileAttributesW`（或等价）判断存在：找不到 → 退出码 4；拒绝访问 → 5。
- 占用枚举：Restart Manager — `RmStartSession` / `RmRegisterResources` / `RmGetList` / `RmEndSession`。链系统库 `Rstrtmgr`。**不**调用 `RmShutdown` / `RmRestart`。
- 进程名仍用 Toolhelp 按 pid 映射，与端口查询同口径；不用 RM 的 `strAppName`（窗口标题）作为 `name`。
- 只读，不杀进程、不关句柄。

模块：

- 进程列表：`CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)`。快照失败 → 退出码 5。
- 对每个 PID：`OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ)`（失败则跳过该 pid），`EnumProcessModules` / `EnumProcessModulesEx(LIST_MODULES_ALL)`，`GetModuleBaseNameW`（或 `GetModuleFileNameExW` 再取文件名）与查询名的文件名比较。单个 PID 的模块枚举若超过约 200ms 仍未返回，跳过该 pid（I/O 快照非原子；避免个别挂起进程拖死整次查询）。跳过 Idle（0）与 System（4）。
- v0.6.1 句柄所有权：调用 `process_loaded_module_bounded` 后，该 PID 的进程 HANDLE 完整交给 worker。worker 在枚举**返回之后**、发布完成状态**之前**恰好 `CloseHandle` 一次。调用方在 Hit / Miss / Timeout 之后都不得再关闭。枚举若永久阻塞，线程继续持有有效 HANDLE，禁止为消除表面泄漏提前 `CloseHandle`。已退出进程（`GetExitCodeProcess` 非 `STILL_ACTIVE`）仍由调用方在移交前关闭。这里关闭的是本工具 `OpenProcess` 得到的查询句柄，不是用户文件占用句柄，也不改变跳过语义、退出码或输出。
- 大小写不敏感。查询串若含路径，只取最后一段。
- 链系统库 `psapi`。不卸载模块、不杀进程。

PID：

- 进程快照：`CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS)`。快照失败 → 退出码 5。PID 不在快照 → 退出码 4。
- TCP 表与端口查询相同：`GetExtendedTcpTable` + `TCP_TABLE_OWNER_PID_LISTENER`，按 `dwOwningPid` 过滤。不 `OpenProcess`。
- `name` 来自同一 Toolhelp 映射。
- 不枚举该 pid 的文件句柄 / 模块列表。

服务：

- SCM 是 **I/O**。`OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT)`；失败且 `ERROR_ACCESS_DENIED` → 退出码 5。
- `OpenServiceW(..., SERVICE_QUERY_STATUS)`：`ERROR_SERVICE_DOES_NOT_EXIST` → 退出码 4；`ERROR_ACCESS_DENIED` → 5。
- `QueryServiceStatusEx(..., SC_STATUS_PROCESS_INFO, SERVICE_STATUS_PROCESS)`：失败 → 5。
- `dwProcessId == 0`（含 `SERVICE_STOPPED`）→ 退出码 1，`not_running`。`dwProcessId != 0` → 成功，即使状态为 `SERVICE_PAUSED` / `SERVICE_START_PENDING`。
- `name` 用既有 Toolhelp 映射。找不到进程名则空串，仍成功（PID 来自 SCM）。
- 链系统库 `Advapi32`。只读，不停服务、不改配置。

UDP：

- 枚举：`GetExtendedUdpTable`，`UDP_TABLE_OWNER_PID`，分别查询 `AF_INET`（`MIB_UDPTABLE_OWNER_PID`）与 `AF_INET6`（`MIB_UDP6TABLE_OWNER_PID`）。
- 记录：`dwOwningPid`、本地地址、本地端口。匹配用户给出的端口。UDP 无 LISTEN 过滤。
- **不**关闭套接字，不 `bind`/`connect`/发包探测。
- 进程名仍用既有 Toolhelp 映射。
- 读表失败 → 退出码 5。链系统库仍为 `iphlpapi`（v0.1 已链，本版不追加）。

socket：

- TCP：`GetExtendedTcpTable`，`TCP_TABLE_OWNER_PID_ALL`，分别读取 `AF_INET` 与 `AF_INET6`，按 `dwOwningPid` 过滤。表增长时按 `ERROR_INSUFFICIENT_BUFFER` 重新分配并重试。
- UDP：`GetExtendedUdpTable`，`UDP_TABLE_OWNER_PID`，同样分双栈并按 owning PID 过滤。
- IPv4 `scope_id` 为 null。IPv6 保存 `dwLocalScopeId` / 非 LISTEN 行的 `dwRemoteScopeId`，含 0。
- TCP 状态按 Windows `MIB_TCP_STATE` 映射。`LISTEN` 的 remote 为 null。UDP 的 remote 与 state 为 null。本机 `GetExtendedTcpTable` 会把 LISTEN 的 `dwState` 报成 0 且远端端口为 0；这种情况按 `LISTEN` 解释，其它状态值不变。
- 进程不在 Toolhelp 快照 → 退出码 4。拒绝访问 → 5。其它必要 API 失败 → 1（`io_error`）。IPv6 返回 `ERROR_NOT_SUPPORTED` 时该族为空。
- 不抓包、不调用 netstat、不为查询发起连接。

打开的文件（`ownx files`）：

- `OpenProcess(PROCESS_DUP_HANDLE | PROCESS_QUERY_INFORMATION)`。`ProcessHandleInformation` 在只有 `PROCESS_QUERY_LIMITED_INFORMATION` 时返回 `STATUS_ACCESS_DENIED`，所以不能只开 LIMITED。`ERROR_ACCESS_DENIED` → 退出码 **5**；`ERROR_INVALID_PARAMETER`（进程不存在）→ **4**。其它打开失败 → **1** `io_error`。
- 句柄枚举用 `NtQueryInformationProcess` 的 `ProcessHandleInformation`（数值 51，Windows 8 起）。该 info class **不在官方 SDK 头文件**里，实现自行声明 `PROCESS_HANDLE_TABLE_ENTRY_INFO` / `PROCESS_HANDLE_SNAPSHOT_INFORMATION`，字段布局参考 [Process Hacker phnt](https://github.com/winsiderss/systeminformer/blob/master/phnt/include/ntpsapi.h) 的公开定义，并用 `GetProcAddress(ntdll, "NtQueryInformationProcess")` 调用。`STATUS_ACCESS_DENIED` → **5**，丢弃已收集结果。缓冲区按 `STATUS_INFO_LENGTH_MISMATCH` 放大后重试。
- 对每个句柄 `DuplicateHandle` 到本进程（`DUPLICATE_SAME_ACCESS`）。复制失败的单个句柄跳过。复制出的句柄在本进程 `CloseHandle`，不关闭源进程里的原句柄。
- `NtQueryObject(ObjectTypeInformation)`（info class 2，同样不依赖 SDK 里未公开的完整结构，只读缓冲区开头的 `UNICODE_STRING` 类型名）只保留类型名 `File`。
- 先 `GetFileType`，仅当去掉 `FILE_TYPE_REMOTE` 后等于 `FILE_TYPE_DISK` 才调用 `GetFinalPathNameByHandleW`（`VOLUME_NAME_DOS | FILE_NAME_NORMALIZED`）。管道、字符设备等不得取名称，避免卡死。匿名管道因此不会出现在结果里。
- 路径去掉 `\\?\` 前缀；`\\?\UNC\` 还原为 `\\`。`kind` 优先用最终路径的 `GetFileAttributesW`：带 `FILE_ATTRIBUTE_DIRECTORY` 为 `directory`，否则为 `file`。属性读失败时再看句柄上的 `GetFileInformationByHandleEx(FileAttributeTagInfo)` / `GetFileInformationByHandle`；仍失败则记为 `file`。
- `handle` 是该进程内的句柄值，格式为小写 `0x` 十六进制。
- 进程名仍用 Toolhelp。快照失败时 `name` 为空串，不因此把整次查询打成失败。
- 不列出没有句柄的内存映射文件（含只靠映像映射、没有打开文件句柄的 DLL）。DLL 映像用 `ownx dll`。
- 权限不足是整次 **5**，不返回部分 `files`。单个句柄复制失败、不是 File、不是磁盘文件，或取最终路径失败，则跳过该句柄；这不是整次权限失败。

### 5.2 Linux

端口：

- 读 `/proc/net/tcp` 与 `/proc/net/tcp6`。state `0A`（TCP_LISTEN）且本地端口匹配才入选。
- 端口字段为十六进制（如 `0016` = 22）。IPv4 地址为八位十六进制（小端主机序按常见 `/proc` 约定解析）。
- inode 通过扫描 `/proc/<pid>/fd` 中指向 `socket:[inode]` 的符号链接反查。同一 inode 记下全部去重后的 PID（同一进程的重复 fd 只记一次）。TCP 端口查询对每个持有进程各生成一条监听记录（地址与 family 相同），再按既有 pid / family / address 排序去重。inode 未映射到任何 PID 时，快照内部用 0 表示未知，TCP 查询的 JSON 用 `null` 表示。
- 名来自 `/proc/<pid>/comm`（去换行）。
- 某 PID 在扫描中消失则跳过该 fd。快照**非原子**。
- 不读 `cmdline`、`exe`，不调用 `ss`/`netstat`。
- TCP 与 UDP 端口查询都按 inode 展开全部可见且去重后的 PID。file / dll 不走 socket inode 映射。`ownx pid` 仍只扫描目标进程自己的 fd，不按 inode 反查其它共享进程。

文件：

- `stat` 目标路径：`ENOENT` / `ENOTDIR` → 退出码 4；`EACCES` → 5。
- 扫描 `/proc/<pid>/fd`，对每个 fd `readlink`；跳过 `socket:` / `pipe:` / `anon_inode:` 等非文件目标。对指向文件的 fd 用 `st_dev`+`st_ino` 与目标路径比较（避免相对路径/硬链接字符串歧义）。
- 不扫 `cwd` / `maps` / `exe`。不杀进程、不关 fd。
- 名来自 `/proc/<pid>/comm`。无法打开 `/proc` → 5。

模块：

- 无法打开 `/proc` → 5。
- 对每个 `/proc/<pid>`：读 `/proc/<pid>/maps` 中带路径的映射；并 `readlink` `/proc/<pid>/exe`（去掉可选的 ` (deleted)` 后缀）。匿名映射与 `[heap]` / `[stack]` / `[vdso]` 等跳过。
- 只比较文件名，大小写敏感。读某个 pid 的 maps/exe 失败则跳过该 pid。
- 名来自 `/proc/<pid>/comm`。

PID：

- `stat("/proc/<pid>")`：`ENOENT` / `ESRCH` → 退出码 4；其它失败（含 `EACCES`）→ 5。
- 读 `/proc/net/tcp` 与 `tcp6` 的全部 LISTEN 行；只扫描 `/proc/<pid>/fd` 收集该进程的 `socket:[inode]`，再与表中 inode 匹配。不扫其它进程的 fd。
- 无法打开 `/proc/net/tcp`（IPv4 表）→ 5。无法打开该 pid 的 `fd` 目录（`EACCES`）→ 5。进程在 `stat` 之后消失则按 4。
- 名来自 `/proc/<pid>/comm`。不读该 pid 的其它文件句柄、cwd、maps。

服务：

- 先做单元名纯函数（§2.6）。非法则 **3** `invalid_input`，此时不访问 `/run`、不调用 `systemctl`。
- `access("/run/systemd/system", F_OK)`：成功才继续；`ENOENT` → **3**，消息「未检测到 systemd」；`EACCES` / `EPERM` → **5**；其它 errno → **1** `io_error`。
- 用 `posix_spawnp("systemctl", …)` 执行 §2.6 的 `show` 参数。不 `system()`、不经 shell、不链接 libsystemd。stdin 为 `/dev/null`。父进程用 `poll` 有界读取两路管道。
- stdout 按行解析 `key=value`（纯函数 `parse_systemctl_show`）。映射见 §2.6 与 §3。`LoadState=not-found` 优先于 `not_running`。
- 成功后的 `name` 只读 `/proc/<MainPID>/comm`，与 `read_comm` 同源。不读 cgroup、不枚举同单元的其它 PID。
- 不 `start` / `stop` / `restart` / `enable`，不写单元文件，不写 cgroup。只查询系统实例。

UDP：

- 读 `/proc/net/udp` 与 `/proc/net/udp6`。本地端口匹配即入选，**不**按 TCP `0A` LISTEN 过滤（UDP 常见 `st=07`）。
- 行格式与 `/proc/net/tcp` 相同，复用 `parse_proc_net_tcp_line`（纯函数），但忽略 `listen` 标记。
- inode 通过扫描 `/proc/<pid>/fd` 中指向 `socket:[inode]` 的符号链接反查 pid；名来自 `/proc/<pid>/comm`。同一 inode 展开全部可见且去重后的 PID。同一 PID 的重复 fd 不另起一行。
- 无法打开 `/proc/net/udp`（IPv4 表）→ 5。`udp6` 不存在不当作整表失败（与 `tcp6` 同口径）。
- **禁止** UDP `connect` / 发包探测，不调用 `ss`/`netstat`。

socket：

- 读取 `/proc/<pid>/net/{tcp,tcp6,udp,udp6}`，再与该进程 `/proc/<pid>/fd` 的 `socket:[inode]` 求交。这些表属于目标**当前网络命名空间**，不是调用方的 `/proc/net`，也不是该进程独占的 socket 列表。
- 不 `setns`、不遍历其它命名空间，不承诺跨命名空间遗留或传递的 socket。表中没有可归属 inode 的行（含 TIME_WAIT）不猜 PID。
- 单个 fd 在 readlink 前消失可以跳过。目录或进程消失重新判定：进程已消失 → 4；进程仍在但目录消失、拒绝访问、readdir 中断或表中途读取/解析失败 → 不得变成空的 `no_socket`。
- IPv6 表缺失只在进程仍在且 `/proc/<pid>/net` 仍在、从而确认该协议入口不存在时，该族为空。IPv4 表缺失不是“协议不支持”。
- 状态按 Linux `tcp_states` 映射，不套用 Windows 数值。UDP 忽略 proc 里的远端列。

打开的文件（`ownx files`）：

- `stat("/proc/<pid>")`：`ENOENT` → **4**；`EACCES` / `EPERM` → **5**；其它失败 → **1** `io_error`。
- 打开 `/proc/<pid>/fd`：`EACCES` / `EPERM` → **5**，不返回部分结果。目录在打开时已不存在：进程也消失 → **4**，否则 → **1** `io_error`。
- 对每个目录项 `readlink`。分类是纯函数 `classify_proc_fd_target`：以 `socket:`、`pipe:`、`anon_inode:` 开头的目标跳过（套接字用 `ownx socket`）。末尾 `" (deleted)"` 则 `deleted=true` 并去掉该后缀。剩下的文本必须以 `/` 开头才保留，相对路径与其它内核伪路径不列出。
- 单个 fd 在 `readlink` 时 `ENOENT`（竞争中消失）则跳过该 fd。单个 fd `EACCES` → 整次 **5** 并丢弃已收集行。`readdir` 失败 → **1** `io_error`，不得变成 `no_file`。
- `kind`：对去掉删除后缀后的绝对路径调用 `lstat`。`S_ISDIR` 为 `directory`，其它类型为 `file`；`lstat` 失败（含已删除路径）为 `file`。`/proc/<pid>/fd/<n>` 本身是符号链接，`lstat` 它恒为 `S_IFLNK`，所以不用它判定 kind。
- `fd` 是目录项的十进制编号。`name` 取 `/proc/<pid>/comm`。
- 不关闭该进程的 fd，不读 `cwd` / `maps` / `exe` 来充数。cwd 只有在它作为 fd 出现且 readlink 为绝对路径时才会出现。

### 5.3 macOS 与其它

v0.9 **非运行目标**。可编译；运行返回 `unsupported_platform`、退出码 **3**。不做 `libproc` / `sysctl` / `launchd`。端口、UDP、文件、dll、pid、socket、files 与 service 查询均如此。macOS 的 service 不套用 Linux 单元名后缀规则：空名仍是 `invalid_input`，其它非空名是 `unsupported_platform`。`files` 在校验 PID 之后才返回 `unsupported_platform`，因此 `files 0` 在 macOS 上仍是 `invalid_input`。

Linux 本机未实跑时，交叉编译成功 ≠ 运行验证通过，发版报告必须注明。

### 5.4 编码

所有文本按 UTF-8 处理（conventions §4）。Windows 入口将宽命令行转为 UTF-8（与 hashx/headx/encx/proctree/pidofx 相同）。

## 6. 非目标

- ❌ 不杀进程、不释放句柄、不关闭套接字、不发送信号、不 `RmShutdown`、不卸载模块、不停/启服务。
- ❌ 不做 explain / ancestry / release（见 §10）。
- ❌ 不做 Unix socket、SCTP。`ownx socket` 包含该进程可见的 TCP 状态（含 ESTABLISHED），但不是全机连接列表。
- ❌ 不做 UDP `connect` / 发包探测（那是 portcheck `--udp`）。`ownx udp` 只读本机占用表，不是扫描器。
- ❌ `ownx pid` 仍只输出 TCP LISTEN，不因 `files` 改口径。`ownx socket` 仍只输出 TCP/UDP 端点。`ownx files` 不列出 `socket:` / `pipe:` / `anon_inode:`，也不列出没有句柄的内存映射与 DLL 映像。不把 `cwd` / `maps` / `exe` 单独追加进 `files`。
- ❌ 不做 Linux 用户会话 systemd（`--user`），不展开服务 cgroup 里的全部进程，不做 macOS `launchd`。
- ❌ 不做端口范围 / 网段扫描、不做 `--port` flag。
- ❌ 不做 TCP connect 可连接性检查（那是 portcheck 的领域）。
- ❌ 不做按进程名查 PID（那是 pidofx 的领域）。不改 pidofx / proctree / portcheck。
- ❌ 不做从 stdin 读端口、路径、模块名、PID 或服务名列表。
- ❌ 不做 macOS 真实现（v0.6）。
- ❌ 不抽取 `xutils-cpp/libs/`（不改 hashx/headx/encx/proctree/watchfile/pidofx 源码与行为）。
- ❌ 不改 `samples/generate.ps1`、`docs/conventions.md`。
- ❌ 不做 man 或 AI 增强层，不安装补全。

## 7. 架构

分层对齐 hashx/headx/encx/proctree/pidofx（conventions §14 的 C++ 翻译）。**不**提取 `libs/`，**不**链接 `pidofx_core`。

```
xutils-cpp/
├─ CMakeLists.txt              # 交叉点：v0.1 已追加 apps/ownx 与 tests/ownx；本版不改根列表
├─ vcpkg.json                  # 不追加依赖（GetExtendedUdpTable 已在 iphlpapi）
├─ apps/ownx/
│  ├─ CMakeLists.txt           # VERSION 0.9.0；Windows 链 Rstrtmgr、psapi 与 Advapi32（iphlpapi 已有）；ntdll 由 GetProcAddress 调用，不追加链接库；Linux 不追加库
│  └─ src/
│     ├─ main.cpp
│     ├─ cli/                  # CLI11：平坦端口 + port/udp/file/dll/pid/socket/files/service 子命令、帮助示例
│     ├─ core/                 # parse_* 与 classify_proc_fd_target / sort_open_files 为纯函数；snapshot_* 为 I/O
│     └─ output/               # 双轨；nlohmann-json 只出现在本层
└─ tests/ownx/
```

### 7.1 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | 平坦 flag、位置参数端口、port/udp/file/dll/pid/socket/files/service 子命令 | vcpkg `cli11` 已有 2.x | 手工 getopt | conventions §5；不新增 CLI 库 | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 已有 3.x | 手写拼接 | 与 hashx/pidofx 同源；仅 output 层 | N/A |
| doctest | 单测与命令级驱动 | vcpkg `doctest` 已有 2.x | Catch2 | 与 hashx 一致。**仅测试，不入发布物** | N/A |
| iphlpapi `GetExtendedTcpTable` | Windows TCP 监听表 | 系统自带 | `GetTcpTable`（无 PID） | v0.1 已选定；链 `iphlpapi`/`ws2_32` | N/A |
| iphlpapi `GetExtendedUdpTable` | Windows UDP 占用表 | 系统自带 | `GetUdpTable`（无 PID）；UDP connect 探测 | v0.6 选定；只读本机表，禁止 connect | N/A |
| Restart Manager `Rstrtmgr` | Windows「谁占用这个路径」 | 系统自带 | 未文档化的句柄表 | v0.2 已选定。它不能按 PID 反查句柄，所以 `files` 不走这条 | N/A |
| `NtQueryInformationProcess(ProcessHandleInformation)` | Windows 按 PID 枚举句柄 | ntdll，Win8+ | `SystemExtendedHandleInformation` 全局枚举；Sysinternals `handle.exe` | 见下文。只读，不新增 vcpkg 依赖 | N/A |
| PSAPI `EnumProcessModules` | Windows 已加载模块 | 系统自带 | Toolhelp 模块快照（不含其它进程细节优势不明显） | v0.3 已选定 | N/A |
| Win32 Toolhelp | Windows 进程名 / PID 是否在快照 | 系统自带 | `QueryFullProcessImageName` | 与 pidofx 同口径；pid 查询用快照判存在 | N/A |
| Advapi32 SCM | Windows 服务状态 / 宿主 PID | 系统自带 | WMI；`sc.exe` | 只读 `QueryServiceStatusEx`；不启停 | N/A |
| `/proc/net/tcp` + inode | Linux TCP 监听表 | 内核接口 | libnl；`ss` | v0.1 已选定；pid 查询只扫目标 pid 的 fd | N/A |
| `/proc/net/udp` + inode | Linux UDP 占用表 | 内核接口 | `ss`；UDP connect | v0.6 选定；不按 LISTEN 过滤 | N/A |
| `/proc/<pid>/fd` readlink | Linux 文件占用、pid 的 socket inode，以及 `files` 的绝对路径 | 内核接口 | `lsof`；`fuser` | v0.2 已选定。`files` 只保留绝对路径，不把 socket/pipe 混进文件列表 | N/A |
| `/proc/<pid>/maps` + `exe` | Linux 已加载模块 | 内核接口 | `lsof`；`pmap` | v0.3 已选定 | N/A |
| `systemctl show` | Linux 服务 MainPID | 发行版自带的 systemd | libsystemd / sd-bus；读 cgroup 猜主进程 | 见下文。不新增 vcpkg 依赖，不链接 libsystemd | N/A |
| `/proc/<pid>/comm` | Linux 服务进程名 | 内核接口 | `cmdline`；cgroup 枚举 | 与本工具其它 Linux 查询同源；只取 MainPID 这一条 | N/A |
| C++20 标准库 | 容器 / 可选类型 / `posix_spawnp` | 实现与 libc 自带 | — | 解析纯函数不引入图库；进程启动用 POSIX，不经 shell | N/A |

根 `CMakeLists.txt` 不把新 `find_package` 做成全局依赖。OpenSSL 仍只给 hashx，libiconv 仍只给 encx。本机 `VCPKG_ROOT` 用 scoop vcpkg，与已跑通的 hashx/pidofx 同一套，不要第二份 vcpkg。Windows 可执行文件另链 `shell32`（UTF-8 命令行）、`Rstrtmgr`（文件占用）、`psapi`（模块枚举）与 `Advapi32`（SCM）。`GetExtendedUdpTable` 与 TCP 共用已链的 `iphlpapi`。Linux 不追加链接库。

不引入 libsystemd / sd-bus 的理由：

- `systemctl show --property=LoadState,ActiveState,SubState,MainPID` 是 systemd 自己的机读接口，输出稳定的 `key=value`。sd-bus 要自己连接系统总线、处理认证并把属性反序列化，解决的是同一个查询。
- libsystemd 为 LGPL-2.1-or-later。静态链进单文件会把 LGPL 义务带进发布物；动态链接则不再是自包含的一个可执行文件。本工具的发布形态是单个原生可执行文件，不为这一条查询增加 vcpkg 依赖。
- 属性解析做成纯函数，可以用文本单测覆盖 not-found / 未运行 / 缺字段，而不必在 CI 里拉起一条总线。

该方案的限制：

- 依赖 `PATH` 上的 `systemctl` 和系统总线。没有 `/run/systemd/system` 时直接 `unsupported_platform`，不回退去猜 cgroup。容器里只有兼容布局、没有 systemd 时也走这一条。
- 只取 MainPID 一行。`Type=oneshot`、已经退出、或 `ActiveState=active` 但 `MainPID=0` 都是 `not_running`，即使 `SubState=exited`。不列出 cgroup 内的工作进程。
- 不查询 `--user` 用户实例，也不切换命名空间。
- `show` 与随后的 `/proc/<pid>/comm` 不是同一瞬间。进程已退出时 `name` 为空串，PID 仍按当时的 MainPID 报告，不声称该进程依然属于这个单元。
- stderr 分类依赖 `LC_ALL=C` 与 `LANGUAGE=C` 下的英文诊断。非零退出又对不上这些英文片段时用 `io_error`，不用 `not_running` 兜底。
- `SubState` 只用于确认 `show` 把请求的属性都打出来了，不单独决定退出码。

`files` 在 Windows 上使用 `ProcessHandleInformation` 的理由与限制：

- `ownx file` 的 Restart Manager 从路径问占用者，没有「给定 PID，列出它的文件句柄」的方向。`files` 需要另一套机制。
- `ProcessHandleInformation`（51）从该进程的句柄表直接给出句柄值，不必扫描全系统。官方 Windows SDK 的 `PROCESSINFOCLASS` 没有这个枚举项，结构体也不在 `winternl.h`。实现按 phnt 的布局自行声明，并用运行时 `GetProcAddress` 取 `NtQueryInformationProcess` / `NtQueryObject`，不链接额外导入库，也不把 ntdll 的未文档化符号写进导入表。
- 替代方案：`NtQuerySystemInformation(SystemExtendedHandleInformation)` 一次取出全系统句柄再按 PID 过滤。它同样未文档化，缓冲更大，而且要在全局表上和别的进程竞争。Sysinternals `handle.exe` 走的就是这类全局枚举，还要启用调试特权；ownx 不启动外部程序，也不为一次只读查询调整本机特权。
- 只保留对象类型 `File` 且 `GetFileType` 为磁盘的句柄。命名管道在 Windows 上也是 File 对象；对它们调用 `GetFinalPathNameByHandleW` 可能永久阻塞，所以类型过滤之后还必须先确认 `FILE_TYPE_DISK`。
- 没有句柄的内存映射（`CreateFileMapping` / 映像映射）不会出现。已加载 DLL 用 `ownx dll`，不从这条列表推断。
- `OpenProcess` 或 `ProcessHandleInformation` 被拒绝时，整次查询是 **5**，已经看到的句柄也不输出。复制单个句柄失败只跳过该句柄：受保护的个别句柄不应把同进程里其余磁盘文件一起变成权限错误。本机实测：同一用户的进程用 `PROCESS_DUP_HANDLE | PROCESS_QUERY_LIMITED_INFORMATION` 能打开，但 info class 51 仍是 `STATUS_ACCESS_DENIED`；改成 `PROCESS_QUERY_INFORMATION` 后可以枚举。
- 句柄值在 `DuplicateHandle` 之前可能已被关闭并复用。这是快照，不是原子视图，与 `/proc` 扫描一样。
- 需要 Windows 8 或更新的系统。本仓库的 Windows 目标已是这一范围。info class 不被接受时返回 `io_error`，不伪装成空的 `no_file`。

## 8. 测试计划

对齐 conventions §6 三层。端口解析、PID 解析、模块名解析、服务名解析、systemd 单元名归一化、`systemctl show` 的 `key=value` 解析与 `/proc/net/tcp`（及同格式的 `/proc/net/udp`）行解析是纯函数；TCP 表、UDP 表、Restart Manager、`EnumProcessModules`、SCM、`systemctl`、`/proc` fd/maps、进程快照与命令级测试必须走真实 I/O，**禁止**把 `GetExtendedTcpTable` / `GetExtendedUdpTable` / RM / `EnumProcessModules` / Toolhelp / `OpenService` / `/proc` / `systemctl` 当纯函数 mock 掉命令级用例。**禁止**用 UDP `connect` 探测当测试。禁止为测试启停真实服务。

### 8.1 核心单元测试（无 I/O）

- `parse_port`：`80`/`65535` 合法；空串、`0`、`65536`、`abc`、`80-90`、`+80`、多余空白非法。
- `parse_pid`：`1`/`6240`/`4294967295` 合法；空串、`0`、`4294967296`、`abc`、`+1`、`-1`、多余空白非法；`error.code=invalid_input`。
- `parse_module_name`：`ntdll.dll` 合法；`C:\Windows\System32\ntdll.dll` 与 `/lib/libc.so.6` 取文件名；空串、仅空白、`/`、`\` 非法。
- `parse_service_name`：`EventLog` / `RpcSs` 合法；空串、仅空白非法；`error.code=invalid_input`。`foo.socket` 对这个函数仍合法（Windows 不套用 systemd 后缀）。
- `normalize_systemd_unit`：`foo` → `foo.service`；`foo.service` 保持；`foo.bar` → `foo.bar.service`；`getty@tty1` → `getty@tty1.service`；`foo.socket.service` 保持。拒绝空串、仅空白、`.service`、`.socket` / `.timer` / `.mount` / `.automount` 等其它后缀、含 `/`、含控制字符。原文与规范名分开。
- `parse_systemctl_show`：`LoadState=not-found`（即使 `MainPID=0`）→ not-found；`ActiveState=inactive` → not-running；`ActiveState=active` 且 `MainPID=0` → not-running；`ActiveState=active` 且 `MainPID` 非 0 → 成功；缺字段、非 `key=value`、`MainPID` 非十进制或溢出 → io error。
- `classify_systemctl_stderr`：`Failed to connect to bus` 优先于其中的 `Permission denied`；`Access denied` / `Interactive authentication required` → permission；`not been booted with systemd` → unsupported。
- 伪造 `/proc/net/tcp` 行：hex 端口 `0050` → 80；state `0A` 入选；非 LISTEN 丢弃；不匹配端口丢弃。
- 伪造 `/proc/net/udp` 行：state `07` 仍解析出本地端口与 inode；`listen` 为 false 但不妨碍 UDP 入选。
- 多监听者按 pid / family / address 排序去重。
- 多占用者按 pid / name 排序、按 pid 去重。
- pid 查询监听行按 port / family / address 排序、同 port+family+address 去重。
- UDP holders 按 pid / family / address 排序、同 pid+family+address 去重。
- `classify_proc_fd_target`：绝对路径保留；`socket:` / `pipe:` / `anon_inode:` 丢弃；`" (deleted)"` 后缀去掉并标记 `deleted`，剩下不是绝对路径则丢弃。
- `sort_open_files`：先按 path，再按 fd 或 handle 数值。同一 path 的两个 fd 都保留。`0x10` 排在 `0x2` 之后（按数值，不按十六进制字符串）。

### 8.2 命令级（拉起真实 `ownx`）

- §2.10 十六条 `--help` 示例各一条测试（`--help` 文本含这十六条命令字符串，含 `ownx socket 0`、`ownx --json socket 0`、`ownx files 0` 与 `ownx --json files 0`）。
- 端口 1 若无人听：退出码 1；若有人听则改用已确认空闲端口断言 `no_listener`。
- `--json 1`（或空闲端口）：envelope `ok=false`，`error.code=no_listener`，`command=ownx`，`version=0.14.0`。
- `ownx port 1` / `ownx --json port <空闲端口>`：与平坦式相同的退出码与 schema（`command=ownx`，含 `port`/`listeners`）。
- `ownx file __ownx_no_such_file__`：退出码 4；`--json` 时 `error.code=not_found`，`command=file`。
- 临时文件无人占用：退出码 1，`error.code=no_holder`（不得为 `no_listener`）。
- 测试进程打开临时文件后 `ownx file <path>` → 0，holders 含测试进程 pid。
- `ownx dll __ownx_no_such_dll__.dll`：退出码 1，人类轨空，stderr 无人加载；`--json` 时 `command=dll`，`error.code=no_holder`（不得为 `no_listener`）。
- `ownx dll ""`：退出码 3，`error.code=invalid_input`。
- `ownx dll` 缺参 / 多余参数：退出码 2。
- `ownx dll` 查询自身可执行文件名（或 Windows `ntdll.dll`）→ 0，holders 含 `ownx` 进程。
- `run_bounded_module_scan`：可控任务立即完成（Hit 与 Miss）时清理回调各恰好一次；先以可注入时钟超时、随后放行任务，超时返回时尚未清理，最终仍恰好一次。不打开真实挂起进程，也不用 sleep 碰运气。生产预算 `kModuleScanBudget` 仍为 200ms。
- `ownx pid 0` / `ownx --json pid 0`：退出码 3，`command=pid`，`error.code=invalid_input`。
- `ownx pid` 缺参 / 多余参数 / `abc`：缺参与多余参数为 2；`abc` 为 3。
- 选一个确认不在进程快照中的 PID：`ownx pid <unused>` → 4，`--json` 时 `error.code=not_found`，`command=pid`。
- 本机 bind `127.0.0.1` 临时端口后 `ownx pid <测试进程 pid>` → 0，`command=pid`，listeners 含该 `port` 且 `proto=tcp`。
- 测试进程无 LISTEN（或查询自身可执行文件对应进程且零监听）→ 退出码 1，`error.code=no_listener`（不得为 `no_holder`）。若该进程碰巧有监听则断言成功路径（`proto=tcp`），与 smoke「零监听退出 1 也可接受」一致。
- `ownx service ""`：退出码 3，`error.code=invalid_input`（所有平台）。
- `ownx service` 缺参 / 多余参数：退出码 2。
- Windows：`ownx service __ownx_no_such_service__` → 4，`--json` 时 `command=service`，`error.code=not_found`。
- Windows：查询本机常见运行中服务（`EventLog` 或 `RpcSs`）→ 0，`command=service`，`pid != 0`，含 `name`；不得含 `holders` / `listeners`。
- Windows：若能发现已停止且 `dwProcessId==0` 的服务 → 退出码 1，`error.code=not_running`（不得为 `no_listener` / `no_holder`）；找不到则 skip 并注明。
- Linux（仅 `__linux__`，且存在 `/run/systemd/system`）：测试运行 `systemctl list-units --type=service --state=running --no-legend --plain`，取一个运行中的单元。`ownx --json service <unit>` 与去掉 `.service` 的名字都退出 0，`command=service`，`result.service` 分别等于用户原文，`pid` 与 `systemctl show -p MainPID` 一致，`name` 与 `/proc/<pid>/comm` 一致。`-q` 只印该 pid。`__ownx_no_such_service__` → 4，`error.code=not_found`。没有 systemd 时 skip 并说明，同时断言退出码 3、消息「未检测到 systemd」。
- Linux：`foo.socket`、含 `/`、含控制字符 → 3，`error.code=invalid_input`（在探测 systemd 之前）。Windows 原有 service 测试全部保留：不存在 → 4，`EventLog` / `RpcSs` → 0，已停止 → 1 或 skip。
- `ownx udp 1` / `ownx --json udp 1`：若无人占用则退出 1，`error.code=no_holder`（不得为 `no_listener`），`command=udp`；若有人占用则改用已确认空闲 UDP 端口兜底。`--help` 文本仍含这两条命令字符串。
- `ownx udp` 缺参 / 多余参数：退出码 2。
- `ownx udp 0` / `ownx udp 65536`：退出码 3，`error.code=invalid_input`。
- 本机 `SOCK_DGRAM` bind `127.0.0.1` 临时端口（**禁止** connect）后 `ownx udp <p>` → 0，`command=udp`，holders 含测试进程 pid 且 `proto=udp`；不得含 TCP `listeners`。
- `-V` → `ownx 0.14.0`。
- 未知 flag → 2；无端口 → 2；多余参数 → 2；`ownx port` / `ownx udp` / `ownx file` / `ownx dll` / `ownx pid` / `ownx service` 缺参 → 2。
- `0` / `65536` / `80-90` / `ownx port 0` → 3。
- 本机 bind `127.0.0.1` 临时端口后 `ownx <p>` 与 `ownx port <p>` → 0，且 listeners 含测试进程 pid。
- Linux（仅 `__linux__` 编译）：测试进程在 `127.0.0.1` listen 后 `dup` 出第二条指向同一 socket 的 fd，再 fork。子进程继承这两条 fd 与同一 socket inode。查询有 5 秒确定期限，读管道不得超过该期限。`ownx <port>` 的 listeners 必须同时包含父 PID 与子 PID，且每个 PID 只出现一次（同一进程多条 fd 不另起一行）。失败、超时，以及测试父进程退出时，只对本用例创建的查询进程和共享监听子进程 `SIGKILL` 并 `waitpid` 回收，不碰其它进程。
- `ownx socket 0`、`ownx --json socket 0`、`ownx socket --json 0`：退出码 3，`command=socket`，`error.code=invalid_input`。缺参、多参、未知选项退出 2，且 JSON `command=socket`。
- Windows / Linux：自建进程在 loopback 临时端口上完成 TCP LISTEN、三次握手后的 ESTABLISHED，以及 UDP bind。`ownx socket <pid>` 退出 0，记录含对应 proto / state；TCP LISTEN 的 remote 为 null，UDP 的 remote 与 state 为 null。查询有确定期限，不无限等待。
- 目标进程没有任何可见端点 → 退出码 1，`error.code=no_socket`，JSON 保留空模型。进程退出后查询 → 4，`error.code=not_found`，`result=null`。
- Linux（仅 `__linux__` 编译）：UDP bind 后 `dup` 再 fork。`ownx udp <port>` 的 holders 同时包含父 PID 与子 PID，且每个 PID 只出现一次。失败、超时和测试父进程退出时只回收本用例创建的进程。
- 5（读表 / SCM 失败）无法构造则 skip 并注明。保留 `ownx pid`、TCP 共享监听和模块超时 HANDLE 回收测试。
- `ownx files 0`、`ownx --json files 0`、`ownx files --json 0`：退出码 3，`command=files`，`error.code=invalid_input`。缺参、多参、未知选项退出 2，且 JSON `command=files`。
- 测试进程自己打开一个临时文件和一个临时目录，查询自身 PID：退出 0，`command=files`，`files` 同时包含这两项且 `kind` 分别为 `file` 与 `directory`。`-q` 只印路径，行内没有 TAB。
- 不存在的大 PID → 4，`error.code=not_found`，`result=null`。
- Windows：测试进程另持有一个匿名管道。查询在确定期限内返回，管道不出现在 `files` 里。

### 8.3 smoke

`scripts/smoke/cases/ownx.ps1` 保留既有用例，版本断言更新到 `0.14.0`。Linux 检测到 `/run/systemd/system` 时，不存在的服务期望退出 4，并用 `systemctl list-units --type=service --state=running --no-legend --plain` 抽一个运行中单元，核对 pid 与 `/proc/<pid>/comm`；未检测到 systemd 时期望退出 3、`unsupported_platform`。两个平台都期望 `files 0` 退出 3、`--json files 0` 的 `command=files` 且 `error.code=invalid_input`；本进程持有临时文件时 `files <pid>` 退出 0 且该项 `kind=file`。不得无故 SKIP、不得 `--filter` 绕过。共享监听与共享 UDP 的父子 PID 回归是 Linux CTest。

## 9. 发布

### 9.1 单文件二进制

- 产物：`ownx.exe` / `ownx`。win-x64 优先。C++ 不交叉编译作为发布手段。
- `-V/--version` 输出 `ownx 0.12.0`。目标本地附注标签 `ownx-v0.12.0`。不覆盖已有标签。
- 语言标准：C++20。

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `ownx.exe` |
| `linux-x64` | `ownx` |

### 9.2 交叉点登记

| 路径 | 本版改动 |
|------|----------|
| `xutils-cpp/CMakeLists.txt` | 不改（v0.1 已接入） |
| `xutils-cpp/vcpkg.json` | 不追加依赖 |
| `xutils-cpp/apps/ownx` | VERSION 0.9.0；新增 `files`。不改既有子命令的行为与 JSON 形状，不改 v0.6.1 句柄所有权，不改其它工具，不链接 libsystemd，不把 ntdll 未文档化符号写进导入表 |
| `xutils-cpp/tests/ownx` | 版本断言 0.9.0；保留既有测试。新增 readlink 分类、排序、`files` 命令级用例 |
| `scripts/smoke.ps1` | 仅 ownx 段：`-V` 断言改为 `0.9.0`；两个平台追加 `files 0` 与持有临时文件的成功路径（ValidateSet 不改） |
| `README.md` | 仅 ownx 行改为 v0.9.0，说明 `files <pid>` |
| `samples/generate.ps1` | 不改 |
| `docs/conventions.md` | 不改 |
| `xutils-dotnet/**`、`xutils-go/**`、既有 C++ 工具源码 | 不碰 |

## 10. 后续候选（未批准，不计入 v0.9.0 完成条件）

v0.9.0 交付 `ownx files <pid>` 的只读文件与目录列表。下面不是本包欠交。内存映射文件、DLL 映像、套接字、管道、cwd/maps 的单独视图、Linux 用户实例、cgroup 全进程展开与 macOS `launchd` 不在本版。

| 演进项 | 说明 | 归属 |
|--------|------|------|
| `ownx explain` / `release` | 先区分只读诊断与修改状态；释放须另行批准并设计确认、权限与 `--dry-run` | 按需 |
| 没有句柄的内存映射 / 当前目录与 maps | `files` 只列打开的文件句柄。映像与 cwd 若要单独列出，另作一版 | 按需 |
| macOS `libproc` / `launchd` | 真运行支持。v0.9 的 macOS 查询仍是 `unsupported_platform` | 按需 |
| man / completion | 按用户需要形成配套体验包 | 按需 |

## 11. v0.10.0：进程文件映射诊断（本版定稿）

本版用户任务：已知 PID，查询该进程映射的文件、虚拟地址区间与区域大小，即使原 fd/handle 已关闭。新增独立 `ownx maps <pid> [--json] [-q|--quiet] [-v|--verbose] [--no-color]`。前述 v0.9.0 等分期说明属于历史；本节是本版新增能力的完整契约。原 file/files/dll/socket/pid/service 定义及 result 形状不变，envelope version 统一为 0.10.0。

### 11.1 结果、命令与错误

每个区域一条记录，不按路径去重，不合并邻接区域；按 start_address 数值升序。模型保存 uint64 地址；JSON 用 `0x` 前缀小写十六进制字符串输出 start_address/end_address，end 为开区间。mapped_bytes 为精确无符号整数 end-start，表示虚拟地址范围大小，不代表 RSS、实际驻留页、文件大小或磁盘占用。每条都有 path，Linux 明确观察到尾部 ` (deleted)` 标记时加 deleted=true，其余省略。

JSON 沿用 envelope，command="maps"；result 为 `{platform,pid,name,maps:[{path,start_address,end_address,mapped_bytes,deleted?}]}`。成功 ok=true/error=null。人类轨默认每行 `path<TAB>start_address-end_address<TAB>mapped_bytes`；quiet 每区域只印路径，允许重复。新输出安全转义反斜杠、C0、DEL、Unicode C1 和行分隔控制字符，JSON 保留模型原字符串。maps 的 -v/-vv 额外诊断仅写 stderr（JSON 亦可）；quiet 优先。maps 不依赖颜色表示信息；统一尊重 --no-color > NO_COLOR > 非 TTY。

- 缺参数、未知选项、多余参数：2/usage_error，在进程访问前发现。
- PID 沿用既有解析：非十进制、0、超过 4294967295：3/invalid_input。
- 目标不存在或确认已退出：4/not_found。
- 整次查询权限不足：5/permission_denied。
- 存在但无符合条件映射：1/no_mapping，ok=false，保留身份与 maps=[]。
- 其它枚举、解析、读取失败：1/io_error，清空部分列表，不伪装完整结果。
- 除 no_mapping 外，失败 result=null。--json 位于子命令前后均有效，参数错误 command 也为 maps。
- macOS 继续 3/unsupported_platform。

帮助提供两条实际可运行示例（先启动任意自建夹具并取得 PID）：PowerShell `ownx maps $PID` 与 Linux shell `ownx --json maps $$`，测试以自建测试进程 PID 展开验证，且核对帮助中的示例文本。

### 11.2 平台、标准及边界

Windows x64 使用 OpenProcess 固定一个进程对象、VirtualQueryEx 逐区域遍历、GetMappedFileNameW 查询 MEM_MAPPED/MEM_IMAGE 文件名。复用本工具 RAII 与 UTF-8 转换；身份取同一进程 HANDLE，不再按 PID 重开。设备路径只根据 QueryDosDeviceW 的本机映射转盘符，无法转换时保留原生路径，不打开映射文件、不猜测路径。页文件支持的无文件名映射跳过；查询文件名期间区域消失时重查确认再跳过，其余 API 失败终止。地址必须严格推进并检查溢出；仅到达目标地址上限属于正常结束，不能把其它失败当 EOF。进程存活检查使用同一 HANDLE。

Linux x64 按 Linux proc_pid_maps(5) 解析五个固定字段（地址、权限、偏移、设备、inode）后保留完整绝对路径及尾部空格，不复用旧 DLL 的 trim 助手。用已打开的 /proc/<pid> 目录与 openat 读取 stat、comm 和 maps，避免 PID 复用混入新进程；前后检查同一目录中的进程状态，僵尸/已退出归 not_found。匿名、堆、栈、共享内存伪名、pipe/socket 不列出。路径文本保持 proc 原文：换行显示为字面 `\012`，无法区分原名中的换行与该字面序列；` (deleted)` 也可能本来就是文件名后缀。deleted 只表达观察到标记，路径不是无歧义的文件身份。不反解 proc 转义，不读 map_files 或文件内容。

活进程映射可能变化，输出不是原子快照。默认只读，无 dump、注入、调试附加、提权、关闭远端句柄、解除映射、kill、服务操作、自动 explain/release、全进程扫描、cwd、分析器、持续监控或 macOS 后端。

标准依据：[VirtualQueryEx](https://learn.microsoft.com/en-us/windows/win32/api/memoryapi/nf-memoryapi-virtualqueryex)、[GetMappedFileNameW](https://learn.microsoft.com/en-us/windows/win32/api/psapi/nf-psapi-getmappedfilenamew)、[proc_pid_maps(5)](https://man7.org/linux/man-pages/man5/proc_pid_maps.5.html)。使用既有系统 API、C++20 标准库、CLI11/nlohmann_json/doctest，不新增依赖。

### 11.3 本版验收

四项必需门禁：windows-release-ctest、windows-release-smoke、linux-release-ctest、linux-release-smoke。两平台 Release 构建全部 C++ 测试并完整 CTest；实产物 version、root/maps help、全部 ownx smoke 及新增功能验收。Linux 以最终已提交 SHA 的唯一克隆、普通用户实跑。

新增纯解析/模型/可控 I/O/API 失败测试及真实辅助进程：关闭原句柄后仍可见、同文件多区域、映像、匿名排除、中文/空格/特殊路径、Linux unlink、尾部空格、数值排序与精度、参数/错误 envelope、权限/退出/空结果/I/O 失败、动态解除映射、流分离、quiet/verbose、颜色及旧命令回归。失败测试缝不能替代两平台真进程核心验收。证据绑定最终 SHA、主干基线、平台、命令、cwd、退出码、stdout/stderr、产物哈希与统计。缺少必需的验证时不创建版本标签。

## 输出失败补丁 0.10.1

本补丁不新增命令或字段。成功查询、人读/JSON、quiet/verbose、帮助与版本输出在 C++ 流写入、短写或刷新失败，或底层 C 标准流刷新失败时返回 **1**。标准输出失败只向 stderr 尝试一次诊断，不向 stdout 追加第二份 JSON；stderr 自身失败不递归诊断。既有非零业务退出码（如用法 2、输入 3、资源 4、权限 5）保留原值，不因输出失败覆盖。Linux 默认 SIGPIPE 行为保持，信号终止不强制映射为 1。

Windows 通过无读端管道验证查询、帮助和版本命令。另覆盖短写、抛错和刷新失败，保留已有的非零业务退出码。

## 帮助与有效查询示例补丁 0.10.2

根描述聚焦「资源持有者与进程资源」。命令表按「按资源查持有者」（port/udp/file/dll/service）与「按进程查资源」（pid/socket/files/maps）分组；平坦式 `ownx <port>` 原样保留。根 footer 仅保留用法导航、真实成功示例和精简退出码；输出列、错误 code、平台细节分别放到已有子命令的 `--help` 与本参考对应章节。全部旧命令、flag、schema 和退出码不变，envelope/version 统一为 0.10.2，0.10.1 流失败修复保持。

根帮助 PowerShell 示例先创建本进程的临时 loopback TCP 监听（系统分配空闲端口），执行 `ownx $listener.LocalEndpoint.Port` 和 `ownx --json pid $PID`，最后在 finally 释放自身监听；两条查询必须退出 0 并命中自建监听。`$PID` 是 PowerShell 当前进程变量，不可照搬到 POSIX。POSIX 示例 `ownx maps $$`、`ownx --json maps $$` 查询当前 shell 映像映射；`$$` 是 POSIX shell 当前进程 PID，不可照搬到 PowerShell。maps 两轨均有真进程成功测试。

`file/files` 帮助明确路径与 PID 的区别，并提供创建临时文件、保持打开、查询、关闭后删除的 PowerShell/POSIX 示例；只清理示例自行创建的资源。测试必须创建受控文件进程并验证目标路径及 PID，不能用不存在资源或 PID 0 冒充成功示例。已有不存在资源/PID 0 负例测试保留，但不再作为根帮助主示例。服务示例是有前提的查询（需已运行且可读的服务）；不自动启停服务。

在 Windows 和 Linux 使用 Release 构建运行 CTest 和冒烟测试，逐条核对帮助示例。
