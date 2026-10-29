# driftx — 本机环境快照与差异

> 状态：v0.5.0 · 技术栈：Go · 版本目标：0.5.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线 · 日期：2026-10-29
> driftx 是 Go 项目（`xutils-go/`）的工具。落地路径：`cmd/driftx` + `internal/driftx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。早期方案中的 resolve / verify / plan / apply、注册表 / VS 工作负载 / 证书 **本版不做**。

## 1. 一句话定位

driftx 把本机**一小撮**环境（PATH 条目、若干常见工具的 which、一组环境变量名）写成 JSON 快照，比较两份快照，或用**当前冻结采集范围**直接对照一份基线；**不是 apply/plan**，不是 envx。v0.3 可对已找到的工具只读 spawn 版本旗标。v0.4 可用 `--tools-file` 追加额外工具名并入 `LookPath`（及可选 `--probe-version`）。v0.5 的 `check` 在内存里采集一次再比较，不写第二份快照。

核心边界（防止功能膨胀）：

- 只有 `snapshot` / `diff` / `check`。不做 `apply`、`plan`、`verify`、`resolve`，不写回环境。`check` 不调用 `WriteDocument`，不修改基线，不修改系统。
- 快照范围写死：PATH 拆条 + 冻结的常见工具 `LookPath` + 冻结的环境变量名。v0.2 可用 `--scope` 开关这三类，**不**改目录本身。v0.3 在 `--scope` 含 `tools` 且 `--probe-version` 时，对 `found=true` 的条目只读 spawn 冻结版本旗标。v0.4 可用 `--tools-file` 在冻结工具名之后追加额外名；**不**改 PATH 拆条规则，**不**改冻结环境变量名表（不是 `--vars-file`）。不做注册表、VS 工作负载、证书、Windows 服务。
- 写快照文件是 I/O；读 `--tools-file`、环境块、`LookPath`、子进程 `--version`、时钟、主机名都是 I/O。比较两份已加载文档可以纯函数化。禁止把「当前机器环境」、读清单文件或 spawn 当成纯计算。

### 1.1 与 envx / whichx 的分界

| | driftx | envx | whichx |
|--|--------|------|--------|
| 动作 | 快照一小撮环境；比较两份快照；或对照一份基线与当前采集 | 查**一个**进程环境变量 | 解析命令会执行哪个文件 |
| 读什么 | PATH + 冻结工具名（可加 `--tools-file`）+ 冻结变量名（可选 spawn 版本旗标） | 当前进程环境块里恰好一名 | PATHEXT / 候选次序 / `--why` |
| 写 | 只有 `snapshot` 写 JSON 文件（`--dry-run` 不写）。`check` 不落盘 | 不做 | 不做 |
| 退出码检查语义 | `diff` / `check` 无差异=0，有差异=1 | 未设置=1 | `resolve` 未命中=1 |
| which | `os/exec.LookPath`，只记录路径 | 不 which | 完整命令解析 |

脚本里「这个变量现在有没有、值是什么」用 envx；「系统会执行哪个 git」用 whichx；「把这台机器的一小撮环境冻成文件、跟另一份比」用 driftx。本版 **不**调用 envx/whichx，**不**复制 whichx 的 PATHEXT / 占位符 / `--why`。

### 1.2 对标与取舍

| 工具 | 核心能力 | driftx 采纳 | driftx 不采纳 |
|------|----------|-------------|---------------|
| 早期方案 `driftx snapshot/diff` | 环境 Git 的最小闭环 | 子命令 snapshot / diff / check；JSON 文件；`--scope` 取值 `path` / `tools` / `env`；只读 `--version` 探测；`--tools-file` 追加工具名；check 用当前范围对照基线 | resolve / verify / plan / apply；`--scope dotnet`；`--vars-file` / 自定义变量清单；从基线路径启动程序；把空数组猜成 scope |
| POSIX `which` / `command -v` | PATH 上找可执行文件 | `exec.LookPath`（含 Windows PATHEXT 的 OS 语义） | whichx 的健康检查、`--stat`/`--hash` |
| `<tool> --version` | 打印版本首行 | 冻结清单或 `--tools-file` 额外名上 `found=true` 时只读 spawn；超时/非零 → `version=null` | 解析 semver、比较「是否够新」、调用 envx/whichx；按额外名改冻结旗标表 |
| GNU `diff` / diffline | 逐行文本差 | 无 | 统一 diff；快照是结构化比较，不是 diffline |
| envx | 查一个变量 | 只读环境块 | 单变量查询、`--split` 标注 missing/duplicate |

入口形态（conventions §1.1）：snapshot、diff 与 check 是独立动词，故 **子命令式**。快照路径是名词参数。

## 2. 命令面

```
driftx snapshot [选项] <file>
driftx diff [选项] <left> <right>
driftx check [选项] <baseline>
```

缺少子命令、未知子命令 → 退出码 **2**。全局 flag 可出现在子命令之前或之后（如 `driftx --json snapshot env.json` 与 `driftx snapshot --json env.json` 等价；`check` 同样）。

### 2.0 版本分期

| 阶段 | 子命令 / 能力 | 说明 |
|------|--------------|------|
| v0.1 | `snapshot` `diff`；冻结 PATH/工具/变量目录；双轨输出；无差异 0 / 有差异 1 | 已发布 |
| v0.2 | `snapshot` / `diff` 增加 `--scope`：`path` / `tools` / `env`；可重复或逗号分隔；缺省三者全开（与 v0.1 快照形状兼容） | 已发布 |
| v0.3 | `--probe-version`：对 `found=true` 的条目只读 spawn 版本旗标；`tools[].version`；缺省关（只 LookPath，`version=null`） | 已发布 |
| v0.4（已发布） | `--tools-file <path>`：额外一行一个工具名，并入 LookPath（及可选 `--probe-version`）；缺省不加，冻结清单与 v0.3 快照形状兼容 | 已发布 `driftx-v0.4.0`（本补丁不覆盖） |
| v0.4.1（已发布） | 无新 flag。读入时区分合法空数组与 `null`；版本探测只执行已解析路径与冻结 argv | 已发布 `driftx-v0.4.1`（本补丁不覆盖） |
| v0.4.2（已发布） | 无新 flag。覆盖已有快照时先在同目录写临时文件，完整写入、Sync、关闭后再原子替换；此前失败或替换失败都保留原字节并清理临时文件 | 已发布 `driftx-v0.4.2`（本补丁不覆盖） |
| v0.4.3（已发布） | 无新 flag。覆盖仍先完整写入、Sync、关闭再原子替换；文件符号链接跟随到最终普通文件，并在该文件所在目录替换，链接本身保留；已有目标权限不得放宽，临时文件在写入前使用不宽于目标的权限；新文件仍为 `0644`（受 umask 影响） | 已发布 `driftx-v0.4.3`（本补丁不覆盖） |
| v0.4.4（已发布） | 无新 flag、无新 error.code。读快照、`--tools-file` 与覆盖目标在打开前必须是普通文件：FIFO、设备、指向它们的符号链接返回 `not_a_file`（退出码 3），不阻塞、不创建临时文件 | 已发布 `driftx-v0.4.4` |
| **v0.5.0（本版）** | `check <baseline>`：校验参数后完整读取基线，再读显式 `--tools-file`，然后恰好一次内存 `CaptureEx`，交给 `DiffDocumentsWithScope`。不写第二份快照，不修改基线。右侧标识为逻辑 `current` | 已批准功能包。验收不再依赖真实环境或真实系统目录 |
| 更后（仅记录） | 自定义变量清单 / `--vars-file` | 见 §6；本版明确不做 |
| 本阶段非目标 | `resolve` / `verify` / `plan` / `apply`；注册表 / VS 工作负载 / 证书 | 不属于 v0.4 的完成条件；若重启原始大型目标须另行设计、批准，不由未来清单自动授权 |

v0.4 扩展**不得**把 driftx 做成环境配置器、envx、whichx，也**不得**把 `--tools-file` 做成改 PATH / 冻结环境变量名的 `--vars-file`。

v0.4.2 兼容：命令面、退出码与 JSON 形状与 v0.4.1 相同，envelope `version` 与 `-V` 为 `0.4.2`。不新增 flag。`snapshot` 覆盖已有普通文件时不再截断打开旧文件。`--dry-run` 仍不创建、不覆盖。

v0.4.3 兼容：命令面、退出码与 JSON 形状与 v0.4.2 相同，envelope `version` 与 `-V` 为 `0.4.3`。不新增 flag。不改冻结 PATH/env 键表与采集范围。覆盖仍不截断打开旧文件；失败仍保留原字节并清理临时文件。文件链接跟随与权限规则见下文。

v0.4.4 兼容：命令面、退出码表与 JSON 形状与 v0.4.3 相同，envelope `version` 与 `-V` 为 `0.4.4`。不新增 flag，不新增 error.code。目录仍是 `not_a_file`。非普通文件在打开前拒绝，避免在 FIFO 上阻塞；不存在的路径仍按新文件创建；链接跟随、权限映射与原子替换语义不变。

v0.5.0：新增子命令 `check`。snapshot / diff 的行为与磁盘 schema `driftx.snapshot.v1` 不变。envelope `version` 与 `-V` 为 `0.5.0`。不新增 error.code。不从空数组推断历史 scope，不升级基线 schema。`--probe-version` 仍缺省关；check 上显式打开时，只探测本次 `LookPath` 得到的路径。

**`--probe-version` 缺省关（写死，不用 `--no-version`）**：conventions §1.2 规定布尔 flag 默认为 false，不成对 `--xxx` / `--no-xxx`（`--no-color` 除外）。因此本版不采用「缺省开探测 + `--no-version` 关掉」，也不另开豁免。未传 `--probe-version` 时行为与 v0.2 相同：只 `LookPath`，不 spawn；JSON 仍写出 `version` 字段且为 `null`（文档字段集相对 v0.2 多此键；缺省关探测时语义仍是「只 which」）。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一结果模型 |
| `-q, --quiet` | 只输出结果本身（见各子命令）。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式，向 **stderr** 写摘要（snapshot：主机名与时间；diff：变更的左右值） |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `--dry-run` | **仅 snapshot**：采集但不写文件。与 `diff` / `check` 同现时忽略（二者都不修改系统状态；check 本身也不落盘） |
| `--scope <token>` | **snapshot、diff 与 check**：采集/比较范围，取值 `path` / `tools` / `env`（§2.1.1） |
| `--probe-version` | **snapshot 与 check**：对 `found=true` 的工具（冻结清单 + `--tools-file` 额外名）只读 spawn 版本旗标（§2.1.2）。缺省 **关**。与 `diff` 同现时忽略（diff 只比较已写入的 `version`） |
| `--tools-file <path>` | **snapshot 与 check**：额外工具名清单（§2.1.3）。缺省 **不加**。与 `diff` 同现时忽略。check 只在基线验证通过之后读取 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `driftx 0.5.0` |

`--dry-run` 必须提供：snapshot 会写文件（conventions §1.2）。不成对 `--no-dry-run`。不成对 `--no-version`。

无 `-o` / `--output`（文件路径用位置参数）。

#### 2.1.1 `--scope`

取值只能是小写 `path`、`tools`、`env`（PATH 条目 / 工具 which / 冻结环境变量名）。**不是** `--scope dotnet`，也不是自定义工具名或变量名（额外工具名走 `--tools-file`，不是 scope token）。

解析：

- 可重复：`--scope path --scope tools`
- 可逗号分隔：`--scope path,tools`；逗号两侧空白忽略
- 可混用：`--scope path --scope env,tools`
- 重复 token 取并集；规范顺序恒为 `path`、`tools`、`env`（与输入顺序无关）
- **缺省**（未出现 `--scope`）等于三者全开，与 v0.1 快照文档形状兼容：`path` 为 PATH 非空条目，`tools` 冻结 10 项（未传 `--tools-file` 时），`env` 16 项
- 未知 token（`foo`、`PATH`、`dotnet`）、解析后为空（`--scope ,`）→ `error.code="usage_error"`，退出码 **2**
- `--scope` 缺值 → pflag 用法错误，退出码 **2**

snapshot：只采集选中类。未选中的字段仍存在于文档中，值为空数组 `[]`（保持 `driftx.snapshot.v1` 字段集）。未选中类跳过对应 I/O（`tools` 关闭则不 `LookPath`、不 spawn 版本；`env` 关闭则不查冻结变量名；`path` 关闭则不拆 PATH）。**出现 `--tools-file` 时仍读取并校验该文件**（缺文件仍退出 4），即使 `tools` 未选中。元数据（`captured_at` / `os` / `arch` / `hostname` / `path_separator`）始终写入。

diff：只比较选中类。未选中类的差异**不计入** `identical`：`path` 关闭时 `path.equal=true` 且 `added`/`removed` 为空；`tools` / `env` 关闭时对应数组为 `[]`。`os` / `arch` **始终比较**（不属于 `--scope`）。`check` 使用同一规则。v1 快照没有 scope 字段，**不得**把空数组猜成“采集时关掉了某一类”。

#### 2.1.2 `--probe-version` 与冻结版本旗标

缺省关。打开后，仅当 `--scope` 含 `tools` 且该条目 `LookPath` 成功（`found=true`）时，对 **LookPath 解析出的路径**（不是再 which 一次名字，也不是基线文档里的路径）只读 spawn 下表旗标。未找到：`found=false`、`path=null`、`version=null`，**不 spawn**。`--tools-file` 追加的名字同样走此规则。`check` 与 `snapshot` 共用这张表和超时 / `null` / 警告语义。未探测时当前 `version` 保持 `null`，不把基线里的版本字符串抄过来冒充已知版本。

旗标表写死（argv 不含程序名；本版不因 `--tools-file` 改表、不接受自定义旗标）：

| 工具名 | 版本 argv |
|--------|-----------|
| `git` | `--version` |
| `go` | `version` |
| `python` | `--version` |
| `python3` | `--version` |
| `node` | `--version` |
| `dotnet` | `--version` |
| `cmake` | `--version` |
| `gcc` | `--version` |
| `docker` | `--version` |
| `pwsh` | `--version` |

捕获规则：

- 合并 stdout 与 stderr（部分工具把版本打到 stderr，如旧版 `python --version`），取**第一条非空行**，去掉首尾空白与一行内尾随 `\r`。
- 退出码 0 且首行非空 → `version` 为该行。
- 超时、非零退出、启动失败、首行为空 → `version=null`，并向 **stderr** 写一行警告（`-q` / `--json` 抑制提示，JSON 里仍是 `null`）。snapshot **仍退出 0**（采集本身不因单个工具版本失败而失败）。
- **单工具超时上限 1s**（`context` 取消）。不把 snapshot 变成退出码 124；124 仍预留、本版不出现。
- 子进程是 I/O。测试注入可执行夹具或短超时；禁止把 spawn 当纯函数。只执行 LookPath 已经解析出的路径和冻结 argv，不再按工具名搜索 PATH。单次探测最多保留 64KiB 输出，超出部分丢弃并排空管道；超时后结束该子进程。
- 额外工具名不在上表时，argv 仍为 `--version`（与表中非 `go` 行相同）。`go` 无论来自冻结清单还是文件去重后的唯一条目，仍用 `version`。

#### 2.1.3 `--tools-file`

缺省不加。打开后读取 `<path>`，把额外工具名**追加**到冻结 10 项之后再 `LookPath`（及可选 `--probe-version`）。**不**改 PATH 拆条，**不**改冻结 16 个环境变量名，**不是** `--vars-file`。

文件格式（读文件是 I/O）：

- UTF-8；剥 BOM；LF / CRLF / 单独 CR 均可。
- 一行一个工具名；首尾空白忽略。
- 空行、trim 后以 `#` 开头的整行注释 → 跳过。不支持行内 `#` 注释（`git # foo` 的整行视为工具名 `git # foo`）。
- 去重：trim 后与已有项**字符串相等**则跳过（大小写敏感；冻结清单在前，文件内先出现者优先）。
- 非法 UTF-8 → `error.code="invalid_path"`，退出码 **3**。

路径与失败：

- `--tools-file` 缺值 → pflag 用法错误，退出码 **2**。
- 空串、仅空白、单独 `-` → `error.code="invalid_path"`，退出码 **3**。
- 路径指向已有目录，或跟随链接后不是普通文件（FIFO、设备、指向它们的符号链接）→ `error.code="not_a_file"`，退出码 **3**。不打开该路径。
- 文件不存在 → `error.code="not_found"`，退出码 **4**。
- 无权读取 → `error.code="permission_denied"`，退出码 **5**。

行为：

- 未出现 `--tools-file`：`tools` 仍为冻结 10 项（与 v0.3 快照形状兼容）。
- 文件存在但有效名为空（仅空行/注释）：等同未追加，仍为冻结 10 项。
- `--scope` 不含 `tools`：仍读文件；`tools` 仍为 `[]`，不 LookPath、不 spawn。
- 与 `diff` 同现时忽略（不读文件；diff 只比较已写入的 `tools[]`）。
- 与 `check` 同现时：基线必须先通过校验；然后读取该文件。文件失败则不采集、不探测。`--scope` 不含 `tools` 时仍读文件，但 `tools` 仍为 `[]`，不 LookPath、不 spawn。
- 不可重复；后出现的 `--tools-file` 覆盖先前值（pflag 默认）。不接受逗号分隔多路径。
- 额外名仍走 `exec.LookPath`，不调用 whichx。

### 2.2 子命令

#### `snapshot <file>` — 把本机一小撮环境写成 JSON 文件

采集当前进程所见的 PATH、工具清单的 `LookPath`、冻结环境变量名（受 `--scope` 裁剪；`--tools-file` 可追加名；`--probe-version` 时另 spawn 版本），写入 `<file>`。磁盘上的文件是 **快照文档**（§4.5），不是 CLI envelope。

```bash
driftx snapshot env.json
driftx --json snapshot env.json
driftx snapshot --scope path env.json
driftx snapshot --scope tools --probe-version env.json
driftx snapshot --scope tools --tools-file extra.txt env.json
```

规则：

- `<file>` 必需；恰好一个路径。Windows 上同时接受 `/` 与 `\`。
- 单独 `-`、空串、仅空白 → `error.code="invalid_path"`，退出码 **3**（本版不从 stdin 写快照）。
- 路径指向已有目录，或跟随链接后不是普通文件（FIFO、设备、指向它们的符号链接）→ `error.code="not_a_file"`，退出码 **3**。不打开该路径。
- 父目录不存在 → `error.code="not_found"`，退出码 **4**。
- 无权写入 → `error.code="permission_denied"`，退出码 **5**。
- 已有普通文件：**覆盖**（不交互）。覆盖是 I/O。先解析实际写入目标，在该目标所在目录创建临时文件，把完整 JSON 写入、`Sync`、关闭后，再原子替换该目标。Windows 使用 `MoveFileExW`（`MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH`）；其他平台使用同目录 `rename`。替换之前的任何失败，以及替换本身失败，都必须保留目标原字节并删除本次临时文件。禁止先删除旧目标再重试替换。只读目标仍为 `permission_denied`（退出码 5），不替换。
- **新文件**（请求路径不存在，且该路径不是已存在的符号链接）：临时文件模式 `0644`，受 umask 影响。创建后不再 chmod 抬高权限。
- **已有普通文件的权限**：临时文件在写入任何快照字节之前，权限位（`mode & 0777`）不得宽于该文件。以目标权限位创建，并在写入前 chmod 到该权限位（抵消 umask 清位；不会在文件已含数据后才放宽）。替换后目标权限位与覆盖前相同。不复制 setuid / setgid / sticky。`0600` 不得变成 `0644`。Windows 不继承目标 ACL：新文件拿到的是所在目录的默认安全描述符，`chmod` 只切换只读属性，不会复制原目标的 DACL。
- **文件符号链接**（含相对链接与链接链）：跟随到最终非符号链接。相对目标相对于链接所在目录的物理目录解析（先解析父目录里的符号链接），不相对于进程工作目录。目标中的 `..` 不先按字面消掉：把该物理目录与原始目标的目录部分拼成字符串，交给路径解析先展开中间符号链接再处理 `..`，然后接上最终文件名。最终文件尚不存在时仍解析目录部分；该文件缺失仍是断链。绝对目标的目录部分同样先解析再接上文件名。临时文件建在最终普通文件所在目录，原子替换的是该文件；原始链接节点与链接文本保持不变。链接链逐级跟随，最多 40 跳。成环或超过上限则失败，退出码 **3**（`invalid_path`），不修改链上任何节点，不创建临时文件。
- **断链**：链上某一跳的目标不存在则失败，退出码 **4**（`not_found`）。不创建缺失目标，不把符号链接换成普通文件。
- **目录**：请求路径经跟随（`stat`）后是目录，含指向目录的符号链接 → `not_a_file`，退出码 **3**。不删除目录，不替换链接。下层写入在确认目标是目录时直接失败，不创建临时文件、不删除目录。
- **非普通文件**：请求路径经跟随（`stat`）后不是普通文件（FIFO、字符设备、套接字，含指向它们的符号链接）→ `not_a_file`，退出码 **3**。不打开该路径，不创建临时文件，不修改 FIFO 或链接。目标不存在时仍按新普通文件创建。
- `--dry-run`：仍采集并出报告，`written=false`，不创建/不覆盖文件。
- 缺少 `<file>`、多余位置参数、未知 flag、未知子命令、非法 `--scope`、`--tools-file` 缺值 → 退出码 **2**。
- `--tools-file` 指向的清单不存在 → 退出码 **4**（先于写快照）。
- 采集本身：某个工具未找到、某个变量未设置、某个版本探测失败 **不是失败**，记入文档后退出 **0**。

人类轨（默认，三者全开）：

```
file     env.json
written  true
os       windows
path     42
tools    6/10 found
env      9/16 set
```

`--scope path` 时 `tools` 为 `0/0 found`、`env` 为 `0/0 set`（空数组；信息不靠颜色）。

`-q`：stdout 一行即目标路径（dry-run 仍打印该路径）。
`-v` 且非 `-q`：stderr 追加 `driftx: captured_at=... hostname=...`。

#### `diff <left> <right>` — 比较两份快照

读取两份 §4.5 文档，按结构化字段比较（不是逐行文本 diff；那是 diffline）。`--scope` 只影响比较集合，不改读入校验。`--probe-version` 忽略。`--tools-file` 忽略。

```bash
driftx diff before.json after.json
driftx --json diff before.json after.json
driftx diff --scope path before.json after.json
```

比较集合：

- **始终计入**：`os`、`arch`
- **受 `--scope` 开关，缺省全开**：PATH 条目（顺序敏感；Windows 下比较前规范化大小写与 `/` `\`）、工具名的 found/path/**version**、环境变量的 set/value
- **不计入差异**：`captured_at`、`hostname`（元数据；`-v` 可在 stderr 打印）

PATH 比较（仅 `--scope` 含 `path` 时）：

- 规范化后序列相同 → path 无差异。
- 多重集合相同但顺序不同 → `reordered=true`，`added`/`removed` 为空。
- 其余 → `removed`（仅左）/ `added`（仅右），原文保留。
- 空 PATH 条目（连续分隔符）采集时已跳过，不占位置。

工具 / 环境变量（仅对应 scope 打开时）：

- 两侧 found/set 且规范化后相等 → 不列出。工具还比较 `version`（缺字段或 `null` 与空串等同）。
- 仅左侧有（工具 found 或变量 set）→ `only_left`。
- 仅右侧有 → `only_right`。
- 两侧都有但路径或版本不同 → `changed`。`left`/`right`：路径不同时为路径；路径相同而仅 version 不同时为版本字符串（缺失为 `null`）。

失败场景：

- 文件不是合法 UTF-8 JSON、缺少必需字段、`schema` 不是 `driftx.snapshot.v1` → `error.code="invalid_snapshot"`，退出码 **3**。
- 路径为空 / `-` / 指向目录或非普通文件 → `error.code="invalid_path"` 或 `not_a_file`，退出码 **3**。
- 文件不存在 → `error.code="not_found"`，退出码 **4**。
- 无权读取 → `error.code="permission_denied"`，退出码 **5**。
- 缺参 / 多余参数 / 未知 flag / 非法 `--scope` / `--tools-file` 缺值 → 退出码 **2**。

检查语义（写死）：

- 无差异 → 退出码 **0**，`ok=true`。
- 有差异 → 退出码 **1**，`ok=false`，`error.code="not_identical"`，**`result` 仍给出完整差异报告**。

人类轨（默认，无差异）：

```
left       before.json
right      after.json
identical  true
```

有差异时 `identical  false`，并列出 path / tools / env 段（无色时信息不丢失；颜色仅点缀 +/-）。未选中的 scope 不出现差异行。

`-q`：无差异时 stdout 为空；有差异时每行一条：`path - <entry>` / `path + <entry>` / `path reordered` / `tool <name>` / `env <name>` / `os` / `arch`。
`-v` 且非 `-q`：stderr 打印变更项的左右值。

#### `check <baseline>` — 用当前冻结采集范围对照一份基线

读取一份 §4.5 文档作为左值，按当前 `--scope`、`--tools-file`、`--probe-version` 在内存中采集一次作为右值，再交给与 `diff` 相同的比较。不调用 `WriteDocument`，不生成第二份磁盘快照，不修改基线，不修改系统。`--dry-run` 与 `diff` 一样无额外作用。

```bash
driftx check env.json
driftx --json check env.json
driftx check --scope path env.json
driftx check --scope tools --probe-version --tools-file extra.txt env.json
```

顺序写死：

1. 校验参数。缺参、多余参数、非法 `--scope`、flag 缺值 → 退出码 **2**。此时不读基线、不读工具表、不采集。
2. 完整读取并验证 `<baseline>`（普通文件、UTF-8、JSON、`schema`、`path`/`tools`/`env` 必须是数组）。失败立即返回，不读 `--tools-file`，零采集、零探测。
3. 仅当命令行给出 `--tools-file` 时读取并校验该清单。失败则不采集、不探测。
4. 恰好一次 `CaptureEx`。版本探测只使用本次 `LookPath` 得到的路径和既定 `VersionArgs`。超时、非零、空输出仍是 `version=null` 加 stderr 警告；`-q` / `--json` 抑制警告。绝不执行基线文档中的路径或参数。
5. `DiffDocumentsWithScope`。左标识是用户给出的基线路径，右标识是逻辑 `current`（不是文件路径，也不创建这个名字的文件）。

v1 快照**不记录** scope。不得把空 `tools` / `env` / `path` 猜成“当时没采这一类”，不得补齐字段或升级 schema。部分基线必须在 `check` 上使用与采集时匹配的 `--scope`、`--tools-file` 和 `--probe-version`。

比较规则与 `diff` 相同：

- PATH 顺序敏感；Windows 忽略大小写并把 `/` 与 `\` 视为相同；Unix 区分大小写。
- 工具比较 found / path / version；环境变量比较 set / value。未设置与空串不同。
- `os` / `arch` 始终计入。`captured_at` / `hostname` 不算漂移。
- `--probe-version` 缺省关。基线里已有版本字符串、当前未探测因而为 `null` 时，这是差异，不是“未知所以相同”。

退出：

- 相同 → **0**，`ok=true`。
- 有差异 → **1**，`ok=false`，`error.code="not_identical"`，`result` 仍是完整 CheckReport。
- 用法 **2**；坏快照或非普通文件 **3**；不存在 **4**；权限 **5**。

人类轨（无差异）：

```
baseline   env.json
current    current
identical  true
```

有差异时 `identical  false`，随后的 os / arch / path / tools / env 段与 `diff` 同一投影。

`-q`：无差异时 stdout 为空；有差异时行格式与 `diff -q` 相同。减号一侧是基线，加号一侧是 current。
`-v` 且非 `-q`：stderr 写基线、`current`、本次 `captured_at`，以及变更项左右值。版本探测警告与 snapshot 相同。

### 2.3 stdin 批处理

本版 **不支持** `-` 从 stdin 读快照或批处理。见 §6。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。snapshot 会写文件（I/O）；测试在临时目录执行同名相对路径。

示例 1 — 采集本机一小撮环境：

```bash
driftx snapshot env.json
# → stdout: file / written true / os / path / tools / env 摘要
# → 退出码: 0
# → 写出 env.json（schema=driftx.snapshot.v1；未 --tools-file 则 tools 10 项、env 16 项；未 --probe-version 则 version=null）
```

示例 2 — 比较两份快照：

```bash
driftx diff before.json after.json
# → 两份相同则 identical true，退出码 0；有差异则 identical false，退出码 1
```

示例 3 — 只采集 PATH：

```bash
driftx snapshot --scope path env.json
# → stdout: path 有计数；tools 0/0 found；env 0/0 set
# → 退出码: 0
# → 文档 tools=[]、env=[]；path 仍为 PATH 非空条目
```

示例 4 — 只比较 PATH（忽略工具与环境变量差异）：

```bash
driftx diff --scope path before.json after.json
# → 仅 PATH（及 os/arch）计入 identical；tools/env 差异不使退出码变为 1
```

示例 5 — 探测已找到工具的版本首行：

```bash
driftx snapshot --scope tools --probe-version env.json
# → 退出码: 0
# → found=true 的条目 version 为首行（失败则为 null）；未找到 version=null 且不 spawn
```

示例 6 — 从文件追加额外工具名（冻结 10 项仍在前；缺省不加）：

```bash
driftx snapshot --scope tools --tools-file extra.txt env.json
# → 退出码: 0
# → extra.txt 一行一个名字；空行与 # 注释跳过；与冻结清单重复则跳过，其余追加在 10 项之后
# → 文件不存在 → 退出码 4
```

示例 7 — 用当前采集范围对照基线（不写第二份快照）：

```bash
driftx check env.json
# → stdout: baseline / current / identical
# → 相同退出码 0；有差异退出码 1，结果仍完整
# → 基线字节不变；不出现名为 current 的文件
```

示例 8 — 部分基线必须带上匹配的 scope（v1 不记录 scope，空数组不会被猜成“当时没采”）：

```bash
driftx check --scope path env.json
# → 只比较 PATH 与 os/arch
# → 退出码: 0 或 1
```

示例 9 — 对照版本时显式打开探测，并使用采集时的工具表：

```bash
driftx check --scope tools --probe-version --tools-file extra.txt env.json
# → 未探测的 version=null 不冒充已知版本
# → 不执行基线文档里的路径
# → 退出码: 0 或 1
```

`--json`、`--dry-run`、逗号分隔 `--scope path,tools`、非法 schema、缺文件、超时夹具、`--tools-file` 注释/去重/目录、坏基线零采集用单测覆盖，不全部写入 `--help`。`--help` 至少包含示例 1、2、7。

### 2.5 冻结目录（v0.1 写死，v0.2–v0.4 不改名单）

工具名（`exec.LookPath`，冻结 10 个，顺序固定；仅 `--scope` 含 `tools` 时写入）。v0.4 `--tools-file` **追加**在这 10 项之后，不改本表：

`git` · `go` · `python` · `python3` · `node` · `dotnet` · `cmake` · `gcc` · `docker` · `pwsh`

环境变量名（16 个，不含 PATH——PATH 走专用 `path` 字段；顺序固定；仅 `--scope` 含 `env` 时写入）：

`PATHEXT` · `HOME` · `USERPROFILE` · `GOPATH` · `GOROOT` · `JAVA_HOME` · `PYTHONHOME` · `PYTHONPATH` · `NODE_PATH` · `DOTNET_ROOT` · `TEMP` · `TMP` · `SHELL` · `COMSPEC` · `USER` · `USERNAME`

PATH：`LookupEnv("PATH")` 后按 `os.PathListSeparator` 硬拆（Windows `;`，Unix `:`）。本版 **不做** envx 的引号内分号规则；与 `filepath.SplitList` 对齐，空段跳过。

版本旗标见 §2.1.2。未找到的工具 `found=false` 且 `path=null` 且 `version=null`。未设置的变量 `set=false` 且 `value=null`；已设置但值为空串算 set。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**检查语义（写死）**：`diff` 与 `check` 回答「比较集合内是否相同」。比较集合 = `os`/`arch` + `--scope` 选中类。`check` 的右值是当前内存采集，不是另一份文件。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 / 结果为是 | snapshot 已采集（dry-run 未写盘也算成功；个别工具版本探测失败仍算成功）；diff / check 无差异 |
| 1 | 一般性失败 / 结果为否 | diff 或 check 有差异（result 仍完整） |
| 2 | 用法错误 | 未知子命令、未知 flag、缺参数、多余参数、非法 `--scope`、`--tools-file` 缺值 |
| 3 | 输入无效 | 空路径、`-`、非普通文件、非法 JSON、错误 schema |
| 4 | 资源不存在 | 快照或基线、父目录或不存在的 `--tools-file` |
| 5 | 权限不足 | 读/写被拒绝 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（单工具版本探测超时不提升为命令 124） |

本版实际可能出现的退出码：**0、1、2、3、4、5**。退出码 124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。子命令式：`command` 为 `"snapshot"`、`"diff"` 或 `"check"`；尚未识别子命令时为 `"driftx"`。

成功 snapshot（`driftx --json snapshot env.json`，未探测版本）：

```json
{
  "tool": "driftx",
  "version": "0.5.0",
  "command": "snapshot",
  "ok": true,
  "result": {
    "file": "env.json",
    "written": true,
    "dry_run": false,
    "scope": ["path", "tools", "env"],
    "path_count": 2,
    "tools_found": 1,
    "tools_total": 10,
    "env_set": 1,
    "env_total": 16,
    "snapshot": {
      "schema": "driftx.snapshot.v1",
      "captured_at": "2026-09-17T15:00:00Z",
      "os": "windows",
      "arch": "amd64",
      "hostname": "dev-pc",
      "path_separator": ";",
      "path": ["C:\\Windows\\system32", "C:\\Windows"],
      "tools": [{"name": "git", "found": true, "path": "C:\\Program Files\\Git\\cmd\\git.exe", "version": null}],
      "env": [{"name": "HOME", "set": false, "value": null}]
    }
  },
  "error": null
}
```

（`tools` / `env` 示意为截断；缺省 `--scope` 时写出完整冻结目录。`--probe-version` 且探测成功时 `version` 为版本首行字符串。）

diff 有差异（`ok=false` 且 `result` 仍在）：

```json
{
  "tool": "driftx",
  "version": "0.5.0",
  "command": "diff",
  "ok": false,
  "result": {
    "left": "before.json",
    "right": "after.json",
    "identical": false,
    "scope": ["path", "tools", "env"],
    "os_changed": false,
    "arch_changed": false,
    "path": {
      "equal": false,
      "reordered": false,
      "removed": ["C:\\OldTools"],
      "added": ["D:\\NewTools"]
    },
    "tools": [
      {"name": "gcc", "change": "only_left", "left": "C:\\mingw\\gcc.exe", "right": null}
    ],
    "env": [
      {"name": "JAVA_HOME", "change": "changed", "left": "C:\\Java\\11", "right": "C:\\Java\\17"}
    ]
  },
  "error": {
    "code": "not_identical",
    "message": "snapshots differ"
  }
}
```

用法 / 尚未形成报告时：`ok=false`，`result` 为 `null`，`error` 非空。

check 有差异（`diff.right` 是逻辑 `current`，不是路径）：

```json
{
  "tool": "driftx",
  "version": "0.5.0",
  "command": "check",
  "ok": false,
  "result": {
    "baseline": "env.json",
    "scope": ["path", "tools", "env"],
    "probe_version": false,
    "captured_at": "2026-10-29T12:00:00Z",
    "diff": {
      "left": "env.json",
      "right": "current",
      "identical": false,
      "scope": ["path", "tools", "env"],
      "os_changed": false,
      "arch_changed": false,
      "path": {"equal": true, "reordered": false, "removed": [], "added": []},
      "tools": [],
      "env": [{"name": "HOME", "change": "changed", "left": "/old", "right": "/new"}]
    }
  },
  "error": {"code": "not_identical", "message": "snapshots differ"}
}
```

`captured_at` 是本次内存采集时间，不是基线里的时间。`probe_version` 反映本次 flag，缺省 `false`。

### 4.2 各子命令 result schema

| 子命令 | result 字段 |
|--------|-------------|
| `snapshot` | `file`（非空）、`written`、`dry_run`、`scope`（规范序非空数组）、`path_count`、`tools_found`、`tools_total`、`env_set`、`env_total`、`snapshot`（完整文档，非空） |
| `diff` | `left`、`right`、`identical`、`scope`、`os_changed`、`arch_changed`、`path.{equal,reordered,removed,added}`、`tools[]`、`env[]` |
| `check` | `baseline`、`scope`、`probe_version`、`captured_at`、`diff`（DiffReport；`right` 恒为 `current`） |

`scope` 恒为 `path` / `tools` / `env` 的子集，规范顺序，至少一项。缺省为三者全开。

`tools[]` / `env[]` 无变更时为 `[]`（不用 null）。`change` 取值：`only_left` · `only_right` · `changed`。`left`/`right` 在缺失一侧为 `null`。

人类轨与 `--json` 同源，均渲染同一 `SnapshotReport` / `DiffReport` / `CheckReport`。

### 4.3 错误码（error.code）

`usage_error` · `invalid_path` · `not_a_file` · `invalid_snapshot` · `not_found` · `permission_denied` · `not_identical`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `usage_error` | 2 | 未知子命令 / 未知 flag / 缺参 / 多余参数 / 非法 `--scope` / `--tools-file` 缺值 |
| `invalid_path` | 3 | 空路径、仅空白、单独 `-`；`--tools-file` 空/`-`/非法 UTF-8 |
| `not_a_file` | 3 | 路径是目录或其他非普通文件（快照或 `--tools-file`；含 FIFO、设备、指向它们的符号链接） |
| `invalid_snapshot` | 3 | 非法 JSON、错误 schema、缺字段 |
| `not_found` | 4 | 快照文件、父目录或不存在的 `--tools-file` |
| `permission_denied` | 5 | 读/写权限不足（含 `--tools-file`） |
| `not_identical` | 1 | diff 或 check 有差异（与 result 同时出现） |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 摘要块；`-q` 时 snapshot 一行路径、diff / check 无差异为空 | `-v` 摘要；版本探测警告；用法/输入错误 |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |

颜色仅用于人类轨；不依赖颜色传达唯一信息。

### 4.5 磁盘快照文档（schema `driftx.snapshot.v1`）

UTF-8 JSON，缩进 2 空格，`SetEscapeHTML(false)`。这是跨机器搬运的文件，**不含** CLI envelope。**不含** `scope` 字段（范围只存在于 CLI 报告）。`check` 不补写该字段，也不把 schema 升到新版本。schema 仍为 `v1`：`tools[]` 增加 `version`（可选；旧文件缺该键视为 `null`）。

| 字段 | 说明 |
|------|------|
| `schema` | 恒为 `driftx.snapshot.v1` |
| `captured_at` | UTC RFC3339；diff **忽略** |
| `os` / `arch` | `runtime.GOOS` / `GOARCH`；diff **计入** |
| `hostname` | 采集失败则为 `""`；diff **忽略** |
| `path_separator` | `";"` 或 `":"` |
| `path` | PATH 非空条目数组；`--scope` 不含 `path` 时为 `[]` |
| `tools` | 冻结 10 项（未 `--tools-file` 或有效名为空时），每项 `name`/`found`/`path`/`version`；有额外名则更长；不含 `tools` 时为 `[]` |
| `env` | 冻结 16 项，每项 `name`/`set`/`value`；不含 `env` 时为 `[]` |

`tools[].version`：探测成功为首行字符串；未找到、未探测、超时、非零、空输出均为 `null`。读入时剥 UTF-8 BOM；LF / CRLF 均可。非法 UTF-8 → `invalid_snapshot`。

`path` / `tools` / `env` 必须是 JSON 数组：缺字段为缺少必需字段；`null` 或其他非数组类型为类型错误；`[]` 是合法空集合。不因此把 `captured_at`、`hostname`、`os`、`arch`、`path_separator` 或 `tools[].version` 改成新的必填（`version` 缺键仍视为 `null`）。磁盘文件仍是快照文档，不是 CLI envelope。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 路径参数在 Windows 上同时接受 `/` 与 `\`。
- PATH / 工具路径比较：Windows 忽略大小写，并把 `/` 与 `\` 视为相同；去尾部分隔符，但保留 `C:` 与 `C:\` 的区别。Unix 大小写敏感、不转换分隔符。
- `LookPath` 使用当前进程 PATH（Windows 含 PATHEXT）。这是进程 I/O，测试须注入探针或实建临时 PATH，禁止把 which 当纯函数。
- `--tools-file` 读盘是 I/O。测试写临时文件覆盖空行/`#`/BOM/CRLF/缺文件；禁止把清单解析当「未读盘也能得到名字」。解析字节本身可纯函数化。
- 版本 spawn 使用 LookPath 得到的绝对路径 + 冻结 argv，超时 1s。测试须注入夹具或短超时，禁止把 spawn 当纯函数。
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：Windows `/` 与 `\` 的 PATH 条目在 diff 中视为相同；Unix 冒号拆分；CRLF 快照与 tools-file 可被读取。
- 交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 `apply` / `plan` / `verify` / `resolve`（早期方案后续阶段；本版明确不是配置器）。
- ❌ 不做注册表、VS 工作负载、证书、Windows 服务、文件版本清单。
- ❌ 不做 `--scope dotnet`、任意自定义 scope 名。
- ❌ 不做 `--vars-file` / 自定义环境变量清单（本版 `--tools-file` **只**追加工具名）。
- ❌ 不做 `-o/--output`、stdin 批处理。
- ❌ 不做单变量查询（那是 envx）；不做命令解析全家桶（那是 whichx）。
- ❌ 不做逐行文本 diff（那是 diffline）。
- ❌ 不做 man / completion（本版仅 `--help`）。
- ❌ 不改 envx / whichx 行为与 golden。
- ❌ 不调用 envx / whichx 二进制。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数、`--scope` StringArray、`--tools-file`） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 urlx / sizex 等同一解析器；Cobra 过重。**本阶段不改 go.mod** | N/A |
| `os/exec.LookPath` | 常见工具 which | 标准库 | 自写 PATH 扫描；调用 whichx | 用户指定不改 whichx；LookPath 是 OS which | N/A |
| `os/exec.CommandContext` | 只读 spawn 版本旗标 | 标准库 | 调 whichx；解析文件版本资源 | 子进程是 I/O；1s 超时；不引入新 module | N/A |
| `encoding/json` | 快照文件与机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 urlx | N/A |

不引入 Cobra。不抽跨工具共享库。不依赖 envx/whichx 二进制。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.4 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 改 | 追加临时 tools-file（含 `git`）；`--version` 期望改为 `0.4.0` |
| `.github/workflows/release-go.yml` | 不改 | `driftx-v*` 已覆盖 |
| `README.md` | 改 | 工具状态表 driftx 行改为 v0.4.0 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | 快照是本机 I/O，不新增夹具 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/driftx` |

不改 envx / whichx / urlx / sizex / logx / portcheck 行为与 golden。

v0.4.3 交叉点只动两处版本对齐：`README.md` 的 driftx 行，`scripts/smoke.ps1` 里 driftx 用例的版本期望。不改 `go.mod`、`.github/workflows/*`、冻结 PATH/env 键表。

v0.4.4 交叉点同样只动这两处版本对齐。不改 `go.mod` / `go.sum`、`.github/workflows/*`、冻结 PATH/env 键表，不改其他工具。

v0.5.0 交叉点：`README.md` 的 driftx 行，`scripts/smoke.ps1` 里本工具段（版本期望、`check` 用例，以及只作用于 driftx 子进程的合成环境）。`Invoke-Case` 增加可选环境参数，缺省仍继承调用方环境，其他工具用例不传该参数。不改 `go.mod` / `go.sum`、`.github/workflows/*`、`docs/conventions.md`、冻结 PATH/env 键表。

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。复用 `release-go.yml`（`driftx-v*` 已在白名单）。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/driftx.exe ./cmd/driftx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/driftx     ./cmd/driftx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/driftx     ./cmd/driftx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `driftx.exe` |
| `linux-x64` / `osx-arm64` | `driftx` |

- 版本 `0.5.0`，独立附注标签 `driftx-v0.5.0`。不覆盖 `driftx-v0.4.4`。
- `-V/--version` 输出 `driftx 0.5.0`。
- 项目位置：`xutils-go/cmd/driftx/` + `xutils-go/internal/driftx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；Unix 权限用例须在 Unix 实跑。未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 urlx：`cli` 装配 pflag / 颜色 / 调度；`core` 产出 `SnapshotReport` / `DiffReport` / `CheckReport`；`output` 只渲染。采集通过可注入 `Probe`（LookupEnv / LookPath / VersionOf / Now / Hostname / GOOS / 分隔符）。
- PATH 拆分与路径规范化、`--scope` 解析、tools-file 字节解析与去并为纯函数并单测；`LookPath`、读 `--tools-file`、版本 spawn、写文件、时钟为 I/O。`--scope` 关闭 `tools` 或未 `--probe-version` 时测试探针不得被 spawn。`check` 在坏基线或工具表失败时不得调用 `CaptureEx`。
- Unix 上 FIFO、指向 FIFO 的符号链接与临时目录里的套接字，在 `diff` 两侧、`--tools-file`、snapshot 目标和 `check` 基线上须在打开前返回 `not_a_file`（退出码 3）；FIFO 仍是 FIFO，且没有残留临时文件。字符设备用可注入的文件元数据验证，不打开、不扫描、不清理真实 `/dev`。用例放在 `t.TempDir()`，并加超时，避免回归时卡死。
- 写快照是 I/O。覆盖测试须先放入旧字节：临时目录中正常覆盖后内容为新文档且无 `.driftx-*.tmp`；`Sync` 失败与替换失败（目标为目录）时旧字节或目录保留，临时文件不残留。相对文件链接与链接链只更新最终普通文件，链接文本不变；`s -> real/sub` 且 `link -> s/../t.json` 时新内容落在 `real/t.json`，字面 `./t.json` 不得被创建或覆盖。失败后链接与旧目标原字节都不变。断链不创建目标、不把链接换成普通文件。指向目录的链接保持 `not_a_file`，目录与链接都保留。Unix 上 `0600` 覆盖后仍为 `0600`，且替换前临时文件权限不宽于 `0600`；新文件与同目录按 `0644` 创建（受 umask）的权限一致。Windows 上可构造的文件链接须实跑。禁止把写盘当纯函数，禁止用真实秘密当夹具。
- 命令级：进程内 `cli.RunWith` 注入完整合成 Probe，不把真实 PATH / 环境写成快照。需要真实子进程的版本夹具清空继承环境，只留启动所需白名单和合成变量。版本探测用 testdata 夹具覆盖成功首行 / stderr 首行 / 非零 / 超时。`--tools-file` 覆盖注释/空行/去重/缺文件/目录。
- `check` 覆盖相同与差异、scope、PATH 重排与平台大小写、环境缺失与空值、额外工具、版本关闭 / 失败 / 超时、坏基线零采集、历史路径不执行、基线字节不变。
- `--help` 示例均有对应测试（临时目录 + 合成探针；示例 6 与 9 写 `extra.txt`）。逗号分隔与重复 `--scope` 用单测覆盖。
- 跨平台显式用例：Windows `/` `\` PATH 条目视为相同；Unix 冒号拆分；CRLF JSON 与 tools-file 可读；空值 vs 未设置。
- 交叉点（最小）：见 §7.2。

## 10. v0.4 范围冻结

v0.4 只交付 `--tools-file` 追加工具名并入 LookPath（及可选 `--probe-version`）。该历史范围已发布，不在 v0.5 重开。

## 11. v0.5 范围冻结

本版交付 `check`：基线快照直接对照当前冻结采集范围，并同包收口验收对真实环境与真实系统目录的依赖。不做 apply/plan，不升级 `driftx.snapshot.v1`，不从空数组推断 scope，不执行基线中的路径。不改冻结 PATH/env 键表，不覆盖 `driftx-v0.4.4`。
