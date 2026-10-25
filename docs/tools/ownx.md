# ownx — 查询谁占用指定 TCP/UDP 端口、文件、已加载模块、某进程在听哪些 TCP 端口，或某服务对应哪个进程

> 状态：v0.6.2 补丁定稿 · 技术栈：C++（CMake + vcpkg，C++ 线第七个工具）· 版本目标：0.6.2 · 日期：2026-10-18
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> v0.1 已发布平坦式 `ownx <port>` 查 TCP LISTEN。v0.2 已发布 `ownx port` 别名与 `ownx file`。v0.3 已发布 `ownx dll`。v0.4 已发布 `ownx pid`。v0.5 已发布 `ownx service`。v0.6 把 `ownx udp <port>` 从 §10 升格为本版定稿：列出占用该 UDP 端口的进程（`pid` + `name` + `proto=udp`）。JSON `command=udp`。只查本机谁在听该 UDP 端口，不是扫描器。无人占用 → 退出码 **1**（`error.code` 写死 `no_holder`，**禁止**复用 `no_listener`）。非法 port → **3**。Windows：`GetExtendedUdpTable`（`UDP_TABLE_OWNER_PID`）。Linux：`/proc/net/udp` + `udp6` inode 反查。**禁止** UDP connect 探测（那是 portcheck `--udp`）。保持 `ownx <port>` / `ownx port` 仍只查 TCP LISTEN，与 v0.5 兼容。只读，不杀进程、不关句柄、不停服务。不做 explain / release / ESTABLISHED TCP / 杀进程 / Linux systemd / macOS 真实现。不改 pidofx / proctree / portcheck。
> v0.6.1 是补丁：不新增 flag、不升 minor、不改依赖或 workflow。只修复 Windows `ownx dll` 在单 PID 模块枚举超时后、后台线程稍后结束时进程 HANDLE 无人关闭的问题。调用 `process_loaded_module_bounded` 后句柄所有权交给 worker；worker 在枚举返回后、发布完成状态前恰好 `CloseHandle` 一次。调用方无论 Hit / Miss / Timeout 都不再关闭。永久阻塞的枚举继续持有有效 HANDLE，不提前关闭。每 PID 约 200ms 超时、跳过语义、退出码与输出不变（envelope `version` 升为 `0.6.1`）。
> v0.6.2 是补丁：不新增 flag、不升 minor、不改依赖或 workflow。只修复 Linux TCP 端口查询把同一 socket inode 收成一个 PID 的问题。`inode_to_pid` 改为该 inode 对应去重后的多个 PID；`ownx <port>` / `ownx port` 对共享监听 socket 的每个持有进程各生成一条记录，再沿用既有 pid / family / address 排序去重。Windows 端口枚举、UDP、file、dll、pid、service 路径不变，v0.6.1 的句柄所有权修复保持不变。envelope `version` 升为 `0.6.2`。
> 与 portcheck 分界：portcheck 是连不连得上；ownx 是谁占用该端口 / 某进程在听哪些 TCP 端口 / 某服务对应哪个进程。
> 与 pidofx 分界：pidofx 按进程名查 PID；ownx 按监听端口、打开的文件、已加载模块反查进程，按 PID 反查其 TCP LISTEN 端口，或按服务名反查宿主进程。

## 1. 一句话定位

ownx 查询**谁在监听**用户指定的 TCP 端口、**谁占用**用户指定的 UDP 端口、**谁占用**用户指定的文件、**哪些进程加载了**用户指定的模块、**某进程正在 LISTEN 的 TCP 端口**，或**某 Windows 服务对应的进程**；**只读，不杀进程、不释放句柄、不发起连接、不停服务**。

阶段判断（2026-10-24）：v0.6.2 已合入 master，本地附注标签 `ownx-v0.6.2` 指向合并提交 `1bc1356`。这是当前六类查询的交付基线，不因尚无全部资源诊断而被认定为没有可用版本；此处不代表重新验证远端 Release。更完整的资源查询与占用诊断仍是长期方向，按完整用户任务推进，下一包见 §10.1。只读查询与未来可能的释放操作须分别设计、分别授权，不能从长期愿景推导出杀进程、关句柄或启停服务的权限。

当前版本边界：

- 只做「读本机 TCP 监听表 / 读本机 UDP 占用表 / 读文件占用者 / 读已加载模块 / 按 PID 过滤 TCP LISTEN 行 / 只读查询 SCM 服务状态 + 解析进程」，不做 kill / 关闭句柄 / 启停服务 / TCP connect / UDP connect / 端口扫描 / 列出该 pid 打开的全部文件。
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
ownx service <name> [options]
```

入口形态论证（conventions §1.1）：v0.1 只有一个核心动作，故采用平坦式 `ownx <port>`。v0.2 增加文件占用查询；v0.3 再增加模块加载查询；v0.4 增加按 PID 反查监听端口；v0.5 增加按服务名反查宿主进程；v0.6 增加按 UDP 端口反查占用进程。为保持兼容：平坦式 `ownx <port>` **继续可用且只查 TCP LISTEN**；`ownx port <port>` 是同一动作的别名，JSON `command` 仍为 `ownx`，result schema 不变。`ownx udp <port>` JSON `command` 为 `udp`。`ownx file <path>` JSON `command` 为 `file`。`ownx dll <name>` JSON `command` 为 `dll`。`ownx pid <pid>` JSON `command` 为 `pid`。`ownx service <name>` JSON `command` 为 `service`。不提供 `--port` flag。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 平坦式 `ownx <port>`；只查 TCP LISTEN；Windows `GetExtendedTcpTable` + Linux `/proc/net/tcp`+inode；双轨 | 最小可用集 |
| v0.2（已发布） | `ownx port <port>` 别名（同数据模型）；`ownx file <path>`（Win Restart Manager / Linux `/proc/<pid>/fd` readlink） | 已实现、合入 master 并以 `ownx-v0.2.0` 打标签发布（本版不覆盖） |
| v0.3（已发布） | `ownx dll <name>`：列出加载了该模块的进程（Win `EnumProcessModules` / Linux `/proc/<pid>/maps` 或 exe） | 已实现、合入 master 并以 `ownx-v0.3.0` 打标签发布（本版不覆盖） |
| v0.4（已发布） | `ownx pid <pid>`：列出该进程正在 LISTEN 的 TCP 端口（`port` + `proto=tcp`） | 已实现、合入 master 并以 `ownx-v0.4.0` 打标签发布（本版不覆盖） |
| v0.5（已发布） | `ownx service <name>`：查出该服务对应的进程（`pid` + `name`）；Windows SCM 只读；Linux 退出 3 | 已实现、合入 master 并以 `ownx-v0.5.0` 打标签发布（本版不覆盖） |
| v0.6（已发布） | `ownx udp <port>`：列出占用该 UDP 端口的进程（`pid` + `name` + `proto=udp`）；只读本机表 | 已实现、合入 master 并以 `ownx-v0.6.0` 打标签发布（本版不覆盖） |
| v0.6.1（已发布） | 无新 flag | 只修复 Windows `ownx dll` 超时后延迟完成的进程 HANDLE 回收；已合入并以 `ownx-v0.6.1` 打标签（本版不覆盖、不回退） |
| **v0.6.2（当前交付）** | 无新 flag | Linux TCP 端口查询对共享监听 socket 的每个持有进程各出一条记录；envelope `version` 为 `0.6.2` |
| v0.7.0（下一功能包，待实现） | `socket <pid>` 的 TCP/UDP 端点与 TCP 状态；Linux UDP 共享 socket 的全部可见持有者 | 范围与验收见 §10.1，不是 v0.6.2 的完成条件 |
| 后续候选（未批准） | explain / release、列出该 pid 打开的全部文件、Linux systemd 真实现、macOS 真实现 | 见 §10.2 |

v0.6 兼容：不加 `udp` 时，`ownx <port>` / `ownx port` / `ownx file` / `ownx dll` / `ownx pid` / `ownx service` 的人类轨、JSON `command`（端口仍为 `ownx`，file 为 `file`，dll 为 `dll`，pid 为 `pid`，service 为 `service`）、result schema 与退出码语义与 v0.5 一致（除当时 envelope `version` 升为 `0.6.0`）。保留 v0.1 / v0.2 / v0.3 / v0.4 / v0.5 测试。

v0.6.1 兼容：命令面、退出码、跳过语义与 JSON 字段形状与 v0.6.0 相同（envelope `version` 升为 `0.6.1`）。单 PID 模块枚举仍约 200ms 超时后跳过该 pid。补丁只让超时后稍后结束的 worker 在发布完成状态前关闭一次查询句柄；永久阻塞不提前关闭。不覆盖 `ownx-v0.6.0`。

v0.6.2 兼容：命令面、退出码与 JSON 字段形状与 v0.6.1 相同（envelope `version` 升为 `0.6.2`）。Windows、UDP、file、dll、pid、service 的结果口径不变。Linux TCP 端口查询在多个进程共享同一监听 socket inode 时，`listeners` 包含这些去重后的进程，不再只保留扫描中遇到的第一个 PID。v0.6.1 句柄回收语义仍然有效。不覆盖 `ownx-v0.6.1`。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `QueryResult` |
| `-q, --quiet` | 只输出结果本身：TCP 端口 / UDP / file / dll / service 人类轨一行一个 PID；`pid` 查询一行一个端口号。JSON 轨不受 `-q` 影响。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式：TCP 端口与 UDP 查询人类轨每行 `pid<TAB>name<TAB>address`。`pid` 查询每行 `port<TAB>tcp<TAB>address`。文件 / dll / service 查询无 bind 地址，`-v` 行仍为 `pid<TAB>name`。可叠加 `-vv`：stderr 追加 `listener_count=<n> platform=<...>`、`holder_count=<n> platform=<...>`（file / dll / udp）或 `pid=<n> platform=<...>`（service）。stdout 结果轨不受 `-vv` 影响 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅点缀默认/`-v` 行的 `name` 或 `pid` 查询的 `proto`，无色时仍打印该字段，信息不丢失 |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `ownx 0.6.2` |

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
- 路径存在但无人占用 → 退出码 **1**（`no_holder`）。**禁止**复用 `no_listener`。
- 至少一占用者（已解析到 pid） → **0**。
- 无法 stat/读占用信息（权限） → **5**（`permission_denied`）。
- 只读：不杀进程、不 `RmShutdown`、不关闭句柄、不发送信号。
- 不扫 DLL 映射、服务、PID 反向资源列表。目录若存在则按该路径本身查询占用（不递归「为何删不掉」；那是 `explain`，§10）。
- JSON `command` 为 `file`。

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
| `<name>` | 恰好一个服务名。Windows 用 SCM **服务名**（如 `EventLog`、`RpcSs`），不是显示名。大小写不敏感。原样进入 JSON `result.service` |

规则：

- 缺少服务名或多余位置参数 → 退出码 **2**（`usage_error`）。
- 服务名为空串或仅空白 → 退出码 **3**（`invalid_input`），发生在打开 SCM 之前。空名 **写死退出码 3**，不用 2。
- **Linux / macOS**：本版不做 systemd / `launchd` 真实现 → 退出码 **3**（`unsupported_platform`）。**禁止**假装读 `/proc`、禁止调用 `systemctl`。非空服务名在非 Windows 上一律走此码（空名仍先走 3 `invalid_input`）。
- Windows：服务在 SCM 中不存在（`ERROR_SERVICE_DOES_NOT_EXIST`）→ 退出码 **4**（`not_found`）。
- 服务存在，但未运行或 `dwProcessId == 0` → 退出码 **1**，`error.code` **写死** `not_running`。**禁止**复用 `no_listener` / `no_holder`。
- 服务存在且 `dwProcessId != 0` → **0**，输出该 PID 与 Toolhelp 进程名。
- 无法打开 SCM / 打开服务 / `QueryServiceStatusEx`（`ERROR_ACCESS_DENIED` 等整次查询失败）→ **5**（`permission_denied`）。Windows 退出码 5 若本机造不出则测试 skip 并注明。
- 只读：`OpenSCManager(..., SC_MANAGER_CONNECT)`、`OpenService(..., SERVICE_QUERY_STATUS)`、`QueryServiceStatusEx(SC_STATUS_PROCESS_INFO)`。不 `StartService` / `ControlService` / `ChangeServiceConfig` / `DeleteService`。
- 进程名仍用 Toolhelp 按 pid 映射，与端口 / file / dll / pid 同口径。
- JSON `command` 为 `service`。result 用 §4.6 服务 schema。**不得**混入 `holders` / `listeners` / `port` / `path` / `module`。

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
- Linux 上同一 socket inode 若被多个进程持有，UDP 仍只记录扫描顺序中的第一个 PID。v0.6.2 的多 PID 展开不适用于 UDP。

### 2.8 人类轨

默认一行一个结果。

TCP 端口 / UDP / file / dll / service 默认：`pid<TAB>name`，无表头。

```
1234	sqlservr.exe
```

`-q`（TCP 端口 / UDP / file / dll / service）只印 pid：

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

「无人听 / 无人占用 UDP」示例用端口 **1**（TCPMUX / 本机通常未占用）。「找到监听者 / 找到 UDP 占用者 / 找到占用者 / 找到加载者 / 该 PID 有 LISTEN / 该服务正在运行」路径由测试/smoke 本机 TCP listen、UDP bind（**禁止** connect）、打开临时文件、查询 `ntdll.dll` / 自身 `ownx.exe`、对本进程 PID 查询、或查询本机常见服务（如 `EventLog` / `RpcSs`）覆盖，不写入 `--help`（端口、临时路径、本机模块集合、PID 与服务 PID 不固定）。文件不存在示例用相对名 `__ownx_no_such_file__`（仓库根下不存在该文件）。无人加载模块示例用 `__ownx_no_such_dll__.dll`（不应被任何进程加载）。非法 PID 示例用 **0**（契约写死为 `invalid_input` / 退出码 3，与是否存在 Idle 进程无关）。服务不存在示例用 `__ownx_no_such_service__`（不应作为 SCM 服务名存在）。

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
# → Linux / macOS stderr: 非目标平台；退出码 3（unsupported_platform）
```

示例 10 — service JSON：

```bash
ownx --json service __ownx_no_such_service__
# → stdout: 单个 JSON envelope，tool=ownx，command=service，ok=false，result=null
# → Windows：error.code=not_found，退出码 4
# → Linux / macOS：error.code=unsupported_platform，退出码 3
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

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 ownx 触发场景，不改写 0–5/124 的含义。

| 退出码 | 含义 | ownx 触发场景 |
|--------|------|----------------|
| 0 | 成功 | 至少一个已解析到 pid 的 TCP 监听者、UDP 占用者、文件占用者、模块加载者，或该 PID 至少一条 TCP LISTEN 行，或该服务有宿主 PID |
| 1 | 一般性失败 / 结果为否 | 该 TCP 端口无 LISTEN 行（`no_listener`）；或该 UDP 端口无人占用 / 该文件无人占用 / 该模块无人加载（`no_holder`）；或该 PID 在快照中但零 TCP LISTEN（`no_listener`）；或该服务存在但未运行 / 无 PID（`not_running`） |
| 2 | 用法错误 | 未知 flag、缺少端口/路径/模块名/PID/服务名、多余参数 |
| 3 | 输入无效 | 端口非法（非数字、0、越界、范围，含 `ownx udp`）；模块名为空；PID 非法（非数字、0、溢出）；服务名为空；macOS 等非目标平台；Linux 上 `ownx service`（`unsupported_platform`） |
| 4 | 资源不存在 | `ownx file` 路径不存在（`not_found`）；`ownx pid` 的 PID 不在进程快照（`not_found`）；Windows 上 `ownx service` 的服务不存在（`not_found`）。TCP 端口查询、UDP 查询与 dll 查询不出现此码 |
| 5 | 权限不足 | 无法读取 TCP/UDP 表 / 文件占用信息 / 进程模块表 / 进程快照 / SCM；或表中有 LISTEN/占用/加载行但全部 pid 无法解析 |
| 10-63 | 工具自定义 | 暂无占用（v0.6 不占用自定义段） |
| 124 | 超时 | 预留（v0.6 无超时控制，此码不会出现） |

v0.6 实际可能出现的退出码：**0、1、2、3、4、5**（本机 Windows 实跑覆盖端口 0/1/2/3、UDP 0/1/2/3、文件 0/1/4、dll 0/1/2/3、pid 0/1/2/3/4、service 0/1/2/3/4；5 若无法构造则测试 skip 并注明；macOS 的 3 仅在该平台出现；Linux 的 service 为 3）。

报错策略：

- 用法/输入错误（2/3）发生在读表 / 打开 SCM 之前或平台不受支持时，`result=null`。
- 无人听（1，`no_listener`）/ 无人占用 UDP、文件或无人加载（1，`no_holder`）/ 服务未运行（1，`not_running`）/ 文件、PID 或服务不存在（4）：`result=null`。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。端口查询（含 `ownx port` 别名）`command` 恒为 `ownx`。UDP 查询 `command` 为 `udp`。文件查询 `command` 为 `file`。模块查询 `command` 为 `dll`。PID 查询 `command` 为 `pid`。服务查询 `command` 为 `service`。

成功示例 — 端口（本机 bind 后查询，listeners 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.6.2",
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
  "version": "0.6.2",
  "command": "ownx",
  "ok": false,
  "result": null,
  "error": { "code": "no_listener", "message": "没有进程监听 TCP 端口 1" }
}
```

成功示例 — 文件（holders 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.6.2",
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

出错示例 — 无人占用（退出码 1）：

```json
{
  "tool": "ownx",
  "version": "0.6.2",
  "command": "file",
  "ok": false,
  "result": null,
  "error": { "code": "no_holder", "message": "没有进程占用该文件" }
}
```

成功示例 — dll（holders 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.6.2",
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
  "version": "0.6.2",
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
  "version": "0.6.2",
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
  "version": "0.6.2",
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
  "version": "0.6.2",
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
  "version": "0.6.2",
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

出错示例 — 服务不存在（退出码 4，仅 Windows）：

```json
{
  "tool": "ownx",
  "version": "0.6.2",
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
  "version": "0.6.2",
  "command": "service",
  "ok": false,
  "result": null,
  "error": { "code": "not_running", "message": "服务 Fax 未运行" }
}
```

出错示例 — Linux service（退出码 3）：

```json
{
  "tool": "ownx",
  "version": "0.6.2",
  "command": "service",
  "ok": false,
  "result": null,
  "error": { "code": "unsupported_platform", "message": "ownx service 仅支持 Windows" }
}
```

成功示例 — UDP（本机 bind 后查询，holders 已截断）：

```json
{
  "tool": "ownx",
  "version": "0.6.2",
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
  "version": "0.6.2",
  "command": "udp",
  "ok": false,
  "result": null,
  "error": { "code": "no_holder", "message": "没有进程占用 UDP 端口 1" }
}
```

用法错误（退出码 2）：`result=null`，`error.code="usage_error"`。文件不存在、PID 不在快照或 Windows 服务不存在（退出码 4）：`error.code="not_found"`。端口非法（含 `ownx udp`）、模块名为空、PID 非法、服务名为空（退出码 3）：`error.code="invalid_input"`。Linux `ownx service`（退出码 3）：`error.code="unsupported_platform"`。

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
| `pid` | uint32 | 非 null；Linux 若个别 inode 未映射则为 0（仅当至少另有已解析 pid 时出现在成功结果里）。共享监听 socket 时同一 address 可对应多条不同 pid |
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
| `platform` | string | 否 | 成功时恒为 `windows`（Linux 走错误轨，无 result） |
| `service` | string | 否 | 本次查询的输入服务名（原样进入 result） |
| `pid` | uint32 | 否 | SCM `SERVICE_STATUS_PROCESS.dwProcessId`，非 0 |
| `name` | string | 否 | 与端口查询同口径（Toolhelp `szExeFile`）；解析失败则为空串 |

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

### 4.8 错误码（error.code）

`usage_error` · `invalid_input` · `unsupported_platform` · `no_listener` · `no_holder` · `not_running` · `not_found` · `permission_denied`

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag、缺少端口/路径/模块名/PID/服务名、多余参数 |
| `invalid_input` | 3 | 端口非法（含 `ownx udp`）；模块名为空；PID 非法（非数字、0、溢出）；服务名为空 |
| `unsupported_platform` | 3 | 非 Windows/Linux（含 macOS）；或 Linux / macOS 上的 `ownx service` |
| `no_listener` | 1 | 该 TCP 端口无 LISTEN 行（端口查询）；或该 PID 在快照中但零 TCP LISTEN（pid 查询）。pid 查询不得写成 `no_holder`。`ownx udp` **不得**写成此码 |
| `no_holder` | 1 | 该文件无人占用（文件查询）、该模块无人加载（dll 查询）、或该 UDP 端口无人占用（`ownx udp`，**写死**）。不得写成 `no_listener`。service 查询不得写成此码 |
| `not_running` | 1 | 仅 `ownx service`：服务存在但未运行或无 PID。**写死**此码 |
| `not_found` | 4 | `ownx file` 路径不存在；`ownx pid` 的 PID 不在进程快照；Windows `ownx service` 的服务不存在 |
| `permission_denied` | 5 | 无法读取 TCP/UDP 表、文件占用信息、进程模块表、进程快照或 SCM，或全部 pid 无法解析 |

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

### 5.2 Linux

端口：

- 读 `/proc/net/tcp` 与 `/proc/net/tcp6`。state `0A`（TCP_LISTEN）且本地端口匹配才入选。
- 端口字段为十六进制（如 `0016` = 22）。IPv4 地址为八位十六进制（小端主机序按常见 `/proc` 约定解析）。
- inode 通过扫描 `/proc/<pid>/fd` 中指向 `socket:[inode]` 的符号链接反查。同一 inode 记下全部去重后的 PID（同一进程的重复 fd 只记一次）。TCP 端口查询对每个持有进程各生成一条监听记录（地址与 family 相同），再按既有 pid / family / address 排序去重。inode 未映射到任何 PID 时仍保留一条 `pid=0` 的记录。
- 名来自 `/proc/<pid>/comm`（去换行）。
- 某 PID 在扫描中消失则跳过该 fd。快照**非原子**。
- 不读 `cmdline`、`exe`，不调用 `ss`/`netstat`。
- 多 PID 展开只用于 TCP 端口查询。UDP 仍只取该 inode 扫描顺序中的第一个 PID。file / dll 不走 socket inode 映射。`ownx pid` 仍只扫描目标进程自己的 fd，不按 inode 反查其它共享进程。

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

- **本版不做 systemd 真实现。** `ownx service <name>`（非空名）直接返回 `unsupported_platform`、退出码 **3**。不读 `/proc`、不读 `/etc/systemd`、不调用 `systemctl`。

UDP：

- 读 `/proc/net/udp` 与 `/proc/net/udp6`。本地端口匹配即入选，**不**按 TCP `0A` LISTEN 过滤（UDP 常见 `st=07`）。
- 行格式与 `/proc/net/tcp` 相同，复用 `parse_proc_net_tcp_line`（纯函数），但忽略 `listen` 标记。
- inode 通过扫描 `/proc/<pid>/fd` 中指向 `socket:[inode]` 的符号链接反查 pid；名来自 `/proc/<pid>/comm`。同一 inode 被多个进程持有时仍只取扫描顺序中的第一个 PID，不套用 TCP 端口查询的多 PID 展开。
- 无法打开 `/proc/net/udp`（IPv4 表）→ 5。`udp6` 不存在不当作整表失败（与 `tcp6` 同口径）。
- **禁止** UDP `connect` / 发包探测，不调用 `ss`/`netstat`。

### 5.3 macOS 与其它

v0.6 **非运行目标**。可编译；运行返回 `unsupported_platform`、退出码 **3**。不做 `libproc` / `sysctl`。端口、UDP、文件、dll、pid 与 service 查询均如此。

Linux 本机未实跑时，交叉编译成功 ≠ 运行验证通过，发版报告必须注明。

### 5.4 编码

所有文本按 UTF-8 处理（conventions §4）。Windows 入口将宽命令行转为 UTF-8（与 hashx/headx/encx/proctree/pidofx 相同）。

## 6. 非目标

- ❌ 不杀进程、不释放句柄、不关闭套接字、不发送信号、不 `RmShutdown`、不卸载模块、不停/启服务。
- ❌ 不做 explain / ancestry / release（后续扩展，§10）。
- ❌ 不做 Unix socket、SCTP；不做 ESTABLISHED TCP 连接列表。
- ❌ 不做 UDP `connect` / 发包探测（那是 portcheck `--udp`）。`ownx udp` 只读本机占用表，不是扫描器。
- ❌ 不列出该 pid 打开的全部文件、cwd、maps（v0.4 的 `pid` 只输出 TCP LISTEN 端口；v0.6 的 `udp` 不按 PID 反查）。
- ❌ 不做 Linux systemd / macOS `launchd` 服务查询（v0.5 的 `service` 仅 Windows SCM）。
- ❌ 不做端口范围 / 网段扫描、不做 `--port` flag。
- ❌ 不做 TCP connect 可连接性检查（那是 portcheck 的领域）。
- ❌ 不做按进程名查 PID（那是 pidofx 的领域）。不改 pidofx / proctree / portcheck。
- ❌ 不做从 stdin 读端口、路径、模块名、PID 或服务名列表。
- ❌ 不做 macOS 真实现（v0.6）。
- ❌ 不抽取 `xutils-cpp/libs/`（不改 hashx/headx/encx/proctree/watchfile/pidofx 源码与行为）。
- ❌ 不改 `samples/generate.ps1`、`docs/conventions.md`。
- ❌ 不必为新标签改 `release-cpp.yml` 的 `ownx-v*` glob。
- ❌ 不做 man / shell 补全；不做 AI 增强层。

## 7. 架构

分层对齐 hashx/headx/encx/proctree/pidofx（conventions §14 的 C++ 翻译）。**不**提取 `libs/`，**不**链接 `pidofx_core`。

```
xutils-cpp/
├─ CMakeLists.txt              # 交叉点：v0.1 已追加 apps/ownx 与 tests/ownx；本版不改根列表
├─ vcpkg.json                  # 不追加依赖（GetExtendedUdpTable 已在 iphlpapi）
├─ apps/ownx/
│  ├─ CMakeLists.txt           # VERSION 0.6.2；Windows 链 Rstrtmgr、psapi 与 Advapi32（iphlpapi 已有）
│  └─ src/
│     ├─ main.cpp
│     ├─ cli/                  # CLI11：平坦端口 + port/udp/file/dll/pid/service 子命令、帮助示例
│     ├─ core/                 # parse_port / parse_pid / parse_module_name / parse_service_name / parse_proc_tcp 为纯函数；snapshot_* 为 I/O
│     └─ output/               # 双轨；nlohmann-json 只出现在本层
└─ tests/ownx/
```

### 7.1 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | 平坦 flag、位置参数端口、port/udp/file/dll/pid/service 子命令 | vcpkg `cli11` 已有 2.x | 手工 getopt | conventions §5；不新增 CLI 库 | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 已有 3.x | 手写拼接 | 与 hashx/pidofx 同源；仅 output 层 | N/A |
| doctest | 单测与命令级驱动 | vcpkg `doctest` 已有 2.x | Catch2 | 与 hashx 一致。**仅测试，不入发布物** | N/A |
| iphlpapi `GetExtendedTcpTable` | Windows TCP 监听表 | 系统自带 | `GetTcpTable`（无 PID） | v0.1 已选定；链 `iphlpapi`/`ws2_32` | N/A |
| iphlpapi `GetExtendedUdpTable` | Windows UDP 占用表 | 系统自带 | `GetUdpTable`（无 PID）；UDP connect 探测 | v0.6 选定；只读本机表，禁止 connect | N/A |
| Restart Manager `Rstrtmgr` | Windows 文件占用 | 系统自带 | 未文档化的句柄表 | v0.2 已选定 | N/A |
| PSAPI `EnumProcessModules` | Windows 已加载模块 | 系统自带 | Toolhelp 模块快照（不含其它进程细节优势不明显） | v0.3 已选定 | N/A |
| Win32 Toolhelp | Windows 进程名 / PID 是否在快照 | 系统自带 | `QueryFullProcessImageName` | 与 pidofx 同口径；pid 查询用快照判存在 | N/A |
| Advapi32 SCM | Windows 服务状态 / 宿主 PID | 系统自带 | WMI；`sc.exe` | 只读 `QueryServiceStatusEx`；不启停 | N/A |
| `/proc/net/tcp` + inode | Linux TCP 监听表 | 内核接口 | libnl；`ss` | v0.1 已选定；pid 查询只扫目标 pid 的 fd | N/A |
| `/proc/net/udp` + inode | Linux UDP 占用表 | 内核接口 | `ss`；UDP connect | v0.6 选定；不按 LISTEN 过滤 | N/A |
| `/proc/<pid>/fd` readlink | Linux 文件占用 / pid 的 socket inode | 内核接口 | `lsof`；`fuser` | v0.2 已选定 | N/A |
| `/proc/<pid>/maps` + `exe` | Linux 已加载模块 | 内核接口 | `lsof`；`pmap` | v0.3 已选定 | N/A |
| C++20 标准库 | 容器 / 可选类型 | 实现自带 | — | 解析纯函数不引入图库 | N/A |

根 `CMakeLists.txt` 不把新 `find_package` 做成全局依赖。OpenSSL 仍只给 hashx，libiconv 仍只给 encx。本机 `VCPKG_ROOT` 用 scoop vcpkg，与已跑通的 hashx/pidofx 同一套，不要第二份 vcpkg。Windows 可执行文件另链 `shell32`（UTF-8 命令行）、`Rstrtmgr`（文件占用）、`psapi`（模块枚举）与 `Advapi32`（SCM）。`GetExtendedUdpTable` 与 TCP 共用已链的 `iphlpapi`。

## 8. 测试计划

对齐 conventions §6 三层。端口解析、PID 解析、模块名解析、服务名解析与 `/proc/net/tcp`（及同格式的 `/proc/net/udp`）行解析是纯函数；TCP 表、UDP 表、Restart Manager、`EnumProcessModules`、SCM、`/proc` fd/maps、进程快照与命令级测试必须走真实 I/O，**禁止**把 `GetExtendedTcpTable` / `GetExtendedUdpTable` / RM / `EnumProcessModules` / Toolhelp / `OpenService` / `/proc` 当纯函数 mock 掉命令级用例。**禁止**用 UDP `connect` 探测当测试。

### 8.1 核心单元测试（无 I/O）

- `parse_port`：`80`/`65535` 合法；空串、`0`、`65536`、`abc`、`80-90`、`+80`、多余空白非法。
- `parse_pid`：`1`/`6240`/`4294967295` 合法；空串、`0`、`4294967296`、`abc`、`+1`、`-1`、多余空白非法；`error.code=invalid_input`。
- `parse_module_name`：`ntdll.dll` 合法；`C:\Windows\System32\ntdll.dll` 与 `/lib/libc.so.6` 取文件名；空串、仅空白、`/`、`\` 非法。
- `parse_service_name`：`EventLog` / `RpcSs` 合法；空串、仅空白非法；`error.code=invalid_input`。
- 伪造 `/proc/net/tcp` 行：hex 端口 `0050` → 80；state `0A` 入选；非 LISTEN 丢弃；不匹配端口丢弃。
- 伪造 `/proc/net/udp` 行：state `07` 仍解析出本地端口与 inode；`listen` 为 false 但不妨碍 UDP 入选。
- 多监听者按 pid / family / address 排序去重。
- 多占用者按 pid / name 排序、按 pid 去重。
- pid 查询监听行按 port / family / address 排序、同 port+family+address 去重。
- UDP holders 按 pid / family / address 排序、同 pid+family+address 去重。

### 8.2 命令级（拉起真实 `ownx`）

- §2.10 十二条 `--help` 示例各一条测试（`--help` 文本含这十二条命令字符串）。
- 端口 1 若无人听：退出码 1；若有人听则改用已确认空闲端口断言 `no_listener`。
- `--json 1`（或空闲端口）：envelope `ok=false`，`error.code=no_listener`，`command=ownx`，`version=0.6.2`。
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
- Linux：`ownx service EventLog` 与 `ownx --json service __ownx_no_such_service__` → 退出码 3，`error.code=unsupported_platform`（不得读 `/proc` 假装实现）。
- `ownx udp 1` / `ownx --json udp 1`：若无人占用则退出 1，`error.code=no_holder`（不得为 `no_listener`），`command=udp`；若有人占用则改用已确认空闲 UDP 端口兜底。`--help` 文本仍含这两条命令字符串。
- `ownx udp` 缺参 / 多余参数：退出码 2。
- `ownx udp 0` / `ownx udp 65536`：退出码 3，`error.code=invalid_input`。
- 本机 `SOCK_DGRAM` bind `127.0.0.1` 临时端口（**禁止** connect）后 `ownx udp <p>` → 0，`command=udp`，holders 含测试进程 pid 且 `proto=udp`；不得含 TCP `listeners`。
- `-V` → `ownx 0.6.2`。
- 未知 flag → 2；无端口 → 2；多余参数 → 2；`ownx port` / `ownx udp` / `ownx file` / `ownx dll` / `ownx pid` / `ownx service` 缺参 → 2。
- `0` / `65536` / `80-90` / `ownx port 0` → 3。
- 本机 bind `127.0.0.1` 临时端口后 `ownx <p>` 与 `ownx port <p>` → 0，且 listeners 含测试进程 pid。
- Linux（仅 `__linux__` 编译）：测试进程在 `127.0.0.1` listen 后 `dup` 出第二条指向同一 socket 的 fd，再 fork。子进程继承这两条 fd 与同一 socket inode。查询有 5 秒确定期限，读管道不得超过该期限。`ownx <port>` 的 listeners 必须同时包含父 PID 与子 PID，且每个 PID 只出现一次（同一进程多条 fd 不另起一行）。失败、超时，以及测试父进程退出时，只对本用例创建的查询进程和共享监听子进程 `SIGKILL` 并 `waitpid` 回收，不碰其它进程。
- 5（读表 / SCM 失败）无法构造则 skip 并注明。

### 8.3 smoke

`scripts/smoke.ps1`：`ValidateSet` 已含 `ownx`（不改集合）。保留既有 `-V`、无人听、`--json` envelope、`TcpListener` 命中、`ownx port`、`ownx file`、`ownx dll`、`ownx pid`、`ownx service` 与 `ownx udp` 用例。本版只把 `-V` 断言改为 `0.6.2`。不得无故 SKIP、不得 `--filter` 绕过。共享监听的父子 PID 回归是 Linux CTest，不放进 Windows smoke。

## 9. 发布

### 9.1 单文件二进制

- 产物：`ownx.exe` / `ownx`。win-x64 优先。C++ 不交叉编译作为发布手段。
- `-V/--version` 输出 `ownx 0.6.2`。独立附注标签 `ownx-v0.6.2`。不覆盖 `ownx-v0.1.0` / `ownx-v0.2.0` / `ownx-v0.3.0` / `ownx-v0.4.0` / `ownx-v0.5.0` / `ownx-v0.6.0` / `ownx-v0.6.1`。
- 语言标准：C++20。

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `ownx.exe` |
| `linux-x64` / `osx-arm64` | `ownx` |

### 9.2 交叉点登记

| 路径 | 本版改动 |
|------|----------|
| `xutils-cpp/CMakeLists.txt` | 不改（v0.1 已接入） |
| `xutils-cpp/vcpkg.json` | 不追加依赖 |
| `xutils-cpp/apps/ownx` | VERSION 0.6.2；Linux TCP 端口查询按共享监听 inode 展开全部去重 PID。不改 Windows，不改 v0.6.1 句柄所有权 |
| `xutils-cpp/tests/ownx` | 版本断言 0.6.2；Linux guarded 共享监听回归：查询 5 秒期限，失败、超时与测试父进程退出时只回收本用例的查询进程和监听子进程。保留模块扫描清理回调用例 |
| `.github/workflows/release-cpp.yml` | **不改**（`ownx-v*` 已覆盖） |
| `scripts/smoke.ps1` | 仅 `-V` 断言改为 `0.6.2`（ValidateSet 已有 ownx，其余用例不改） |
| `README.md` | ownx 行改为 v0.6.2，说明补丁只让 Linux TCP 端口查询列出共享监听 socket 的每个进程 |
| `samples/generate.ps1` | 不改 |
| `docs/conventions.md` | 不改 |
| `xutils-dotnet/**`、`xutils-go/**`、既有 C++ 工具源码 | 不碰 |

## 10. 下一功能包与长期方向

### 10.1 v0.7.0：按进程查看 TCP/UDP 端点（待实现）

用户任务：知道目标进程有哪些本地 TCP/UDP 端点、TCP 连向哪里以及连接状态，同时从 UDP 端口查到共享 socket 的全部可见持有进程。Windows 与 Linux 是本包运行目标；不是全功能 lsof，也不取消后续资源诊断方向。以下是下一版本契约，§2–§9 仍描述当前 v0.6.2；实施时须同步晋升正文、版本、帮助与测试，不能只在未来章节声明已完成。

**命令与兼容**

- 新增 `ownx socket <pid> [options]`，继承现有全局 flag，不增加协议/状态过滤选项。旧 `pid <pid>` 继续只查 TCP LISTEN，原 schema、退出码及端口查询别名不变。
- PID 为纯十进制 `1–4294967295`；缺参、多参、未知选项为 2 / `usage_error`，非法 PID 为 3 / `invalid_input`，先校验再读取系统。识别到 `socket` 后的 JSON 用法错误也必须有 `command=socket`，包括 `--json` 后置的情况。
- Linux `udp <port>` 从每 inode 只取首个 PID 扩展为全部可见、去重后的持有 PID，沿用现有排序和 schema。这是对 v0.6.2 明确限制的功能扩展，不追认旧版违约；同一 PID 的多个 fd 不重复输出。

**双轨模型**

- JSON 沿用 envelope，`command=socket`；`result` 含 `platform`、`pid`、`name`、`socket_count`、`sockets`。`name` 沿用现有进程查询口径，`socket_count` 是输出的去重记录数，不保证等于内核 socket 对象数。
- 每条记录固定含 `proto`（`tcp`/`udp`）、`family`（`ipv4`/`ipv6`）、`local`、`remote`、`state`。端点对象固定含 `address`、数值 `port`、`scope_id`；IPv4 scope 为 null，Windows IPv6 保存系统给出的 scope（含 0），Linux procfs 未提供则为 null，不猜测。
- TCP 非 LISTEN 行保留系统返回的远端；TCP LISTEN 的 `remote=null`。UDP 的 `remote=null`、`state=null`，包含已绑定的 UDP，不承诺跨平台查询 UDP 对端；未知字段不填伪造端点。
- TCP 状态按平台官方定义映射为大写名称：`CLOSED`、`LISTEN`、`SYN_SENT`、`SYN_RECV`、`ESTABLISHED`、`FIN_WAIT_1`、`FIN_WAIT_2`、`CLOSE_WAIT`、`CLOSING`、`LAST_ACK`、`TIME_WAIT`，保留平台特有的 `DELETE_TCB` / `NEW_SYN_RECV`；未知原始状态保留为 `UNKNOWN_<十进制值>`，不得按另一平台的数值表解释。
- 按 proto（tcp 先）、family（ipv4 先）、local、remote、state 排序；端点按 address 的 Ordinal 字符串、数值 port、数值 scope 排序，null 在前。按这些可见字段完全相同去重，不按 inode 去重后再声称输出物理 socket 数。
- 默认无表头 TSV：`proto<TAB>local<TAB>remote<TAB>state`；`-v` 追加 family，`-vv` 在 stderr 输出 pid/platform/socket_count。`-q` 优先，stdout 仅 `proto<TAB>local`；`--json` 优先于 `-q`，stderr 不夹带正常诊断。端点显示为 IPv4 `address:port`、IPv6 `[address%scope]:port`（scope 不可用或 0 时省略 `%scope`）；null 显示 `-`。颜色遵循全局优先级。

**结果与失败**

| 情况 | 退出码 / error.code | result |
|------|-------------------|--------|
| 至少一条记录 | 0 / null | 完整查询模型 |
| 进程存在，必要表和 fd 查询成功且无记录 | 1 / `no_socket` | 模型保留，`socket_count=0`、`sockets=[]` |
| 目标进程不存在或查询中确认消失 | 4 / `not_found` | null |
| 必要读取被拒绝 | 5 / `permission_denied` | null |
| 其它必要表读取、枚举或解析失败 | 1 / `io_error` | null，不伪装成 `no_socket` 或完整的部分结果 |
| macOS / 其它未实现平台 | 3 / `unsupported_platform` | null |

**系统接口与可见性**

- Windows：`GetExtendedTcpTable` 的 `TCP_TABLE_OWNER_PID_ALL`，IPv4/IPv6 分别读取；UDP 使用 `GetExtendedUdpTable` 的 `UDP_TABLE_OWNER_PID`。按 owning PID 过滤，保留表增长时的重新分配重试。scope 与状态直接来自官方结构，不抓包、不调用外部 netstat、不为查询发起连接。
- Linux：读取 `/proc/<pid>/net/{tcp,tcp6,udp,udp6}`，再与目标 `/proc/<pid>/fd` 的 socket inode 求交；net 表属于目标进程**当前网络命名空间**，并不是该进程独占的 socket 列表。范围是当前 procfs 可见的 PID 及目标当前 netns 中可归属的 TCP/UDP；不切换/遍历命名空间，不承诺枚举跨命名空间传递或进程切换前保留的 socket，无可归属 inode 的 TIME_WAIT 不猜 PID。
- 非原子快照：单个 fd 在 readlink 前消失可以跳过；目录/进程消失须重新判定目标，拒绝访问、readdir 中断和表中途读取失败不得悄悄变成空结果。IPv6 表缺失只在确认为协议不受支持时按该族为空，其它失败照表报告。
- 使用既有官方系统 API 与内核接口可完成本包，不需要为“正规”强加新库，也不设未来禁止依赖的规则。解析适配须按接口格式、字节序与状态定义测试；许可证、安全维护、平台和发布成本仍按 conventions §10 评估。

**验收与完成**

- 纯解析/模型回归覆盖双栈端点、远端、scope、全部已知及未知状态、UDP null、数值端口排序、去重和异常表行；可控 I/O 故障覆盖权限拒绝、中途失败和消失分类。
- Windows 与普通用户 WSL/Linux 均用自建进程、loopback 临时端口实测 TCP LISTEN、已建立连接、UDP、存在但无 socket、进程退出；测试进程握手同步、限定期限并仅回收自建资源。Linux 增加 UDP fork/dup 共享所有者回归。系统命名空间可见性限制要有隔离解析/路径选择测试，不要求提权修改用户网络环境。
- 覆盖全部参数错误、双轨、quiet/verbose、两个新增 help 示例；保留旧 pid、TCP 共享监听和模块超时 HANDLE 回收回归。完整 CTest、ownx smoke、两平台 Release 产物的 version/help/核心命令均须通过；macOS 仍显式 unsupported，不冒充已支持。
- 上述包通过后即可完成 v0.7.0 开发并进入维护，集成、本地标签和远端发布分别核验；不继续追加所有打开文件、systemd 或 release 才肯收束。

### 10.2 后续候选（未批准，不计入本包完成条件）

| 演进项 | 说明 | 归属 |
|--------|------|------|
| Linux systemd `ownx service` | 真查询 unit → PID；当前仅退出 3 | 按需 |
| `ownx explain` / `release` | 先区分只读诊断与修改状态；释放须另行批准并设计确认、权限与 `--dry-run` | 按需 |
| 列出该 pid 打开的全部文件 | 独立的资源查看任务；不把 socket 包扩成全资源枚举 | 按需 |
| macOS `libproc` | 真运行支持 | 按需 |
| man / completion | 按用户需要形成配套体验包 | 按需 |
