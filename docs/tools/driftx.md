# driftx — 本机环境快照与差异

> 状态：v0.3 本版 · 技术栈：Go · 版本目标：0.3.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线 · 日期：2026-09-18
> driftx 是 Go 项目（`xutils-go/`）的工具。落地路径：`cmd/driftx` + `internal/driftx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。早期方案中的 resolve / verify / plan / apply、注册表 / VS 工作负载 / 证书 **本版不做**。

## 1. 一句话定位

driftx 把本机**一小撮**环境（PATH 条目、若干常见工具的 which、一组环境变量名）写成 JSON 快照，并比较两份快照；**不是 apply/plan**，不是 envx。v0.3 可对已找到的冻结工具只读 spawn 版本旗标，把首行记入 `tools[].version`。

核心边界（防止功能膨胀）：

- 只有 `snapshot` / `diff`。不做 `apply`、`plan`、`verify`、`resolve`，不写回环境。
- 快照范围写死：PATH 拆条 + 冻结的常见工具 `LookPath` + 冻结的环境变量名。v0.2 可用 `--scope` 开关这三类，**不**改目录本身。v0.3 在 `--scope` 含 `tools` 且 `--probe-version` 时，对 `found=true` 的条目只读 spawn 冻结版本旗标。不做注册表、VS 工作负载、证书、Windows 服务、自定义工具清单。
- 写快照文件是 I/O；读环境块、`LookPath`、子进程 `--version`、时钟、主机名都是 I/O。比较两份已加载文档可以纯函数化。禁止把「当前机器环境」或 spawn 当成纯计算。

### 1.1 与 envx / whichx 的分界

| | driftx | envx | whichx |
|--|--------|------|--------|
| 动作 | 快照一小撮环境；比较两份快照 | 查**一个**进程环境变量 | 解析命令会执行哪个文件 |
| 读什么 | PATH + 冻结工具名 + 冻结变量名（可选 spawn 版本旗标） | 当前进程环境块里恰好一名 | PATHEXT / 候选次序 / `--why` |
| 写 | `snapshot` 写 JSON 文件（`--dry-run` 不写） | 不做 | 不做 |
| 退出码检查语义 | `diff` 无差异=0，有差异=1 | 未设置=1 | `resolve` 未命中=1 |
| which | `os/exec.LookPath`，只记录路径 | 不 which | 完整命令解析 |

脚本里「这个变量现在有没有、值是什么」用 envx；「系统会执行哪个 git」用 whichx；「把这台机器的一小撮环境冻成文件、跟另一份比」用 driftx。本版 **不**调用 envx/whichx，**不**复制 whichx 的 PATHEXT / 占位符 / `--why`。

### 1.2 对标与取舍

| 工具 | 核心能力 | driftx 采纳 | driftx 不采纳 |
|------|----------|-------------|---------------|
| 早期方案 `driftx snapshot/diff` | 环境 Git 的最小闭环 | 子命令 snapshot / diff；JSON 文件；`--scope` 取值 `path` / `tools` / `env`；只读 `--version` 探测 | resolve / verify / plan / apply；`--scope dotnet`；自定义清单 |
| POSIX `which` / `command -v` | PATH 上找可执行文件 | `exec.LookPath`（含 Windows PATHEXT 的 OS 语义） | whichx 的健康检查、`--stat`/`--hash` |
| `<tool> --version` | 打印版本首行 | 冻结清单上 `found=true` 时只读 spawn；超时/非零 → `version=null` | 解析 semver、比较「是否够新」、调用 envx/whichx |
| GNU `diff` / diffline | 逐行文本差 | 无 | 统一 diff；快照是结构化比较，不是 diffline |
| envx | 查一个变量 | 只读环境块 | 单变量查询、`--split` 标注 missing/duplicate |

入口形态（conventions §1.1）：snapshot 与 diff 是两个独立动词，故 **子命令式**。快照路径是名词参数。

## 2. 命令面

```
driftx snapshot [选项] <file>
driftx diff [选项] <left> <right>
```

缺少子命令、未知子命令 → 退出码 **2**。全局 flag 可出现在子命令之前或之后（如 `driftx --json snapshot env.json` 与 `driftx snapshot --json env.json` 等价）。

### 2.0 版本分期

| 阶段 | 子命令 / 能力 | 说明 |
|------|--------------|------|
| v0.1 | `snapshot` `diff`；冻结 PATH/工具/变量目录；双轨输出；无差异 0 / 有差异 1 | 已发布 |
| v0.2 | `snapshot` / `diff` 增加 `--scope`：`path` / `tools` / `env`；可重复或逗号分隔；缺省三者全开（与 v0.1 快照形状兼容） | 已发布 |
| **v0.3（本版）** | `--probe-version`：对冻结工具清单里 `found=true` 的条目只读 spawn 版本旗标；`tools[].version`；缺省关（只 LookPath，`version=null`） | 最小切片 |
| 更后（仅记录） | 自定义工具/变量清单 | 见 §6 |
| 明确非目标 | `resolve` / `verify` / `plan` / `apply`；注册表 / VS 工作负载 / 证书 | 本版与更后均不做 apply/plan |

v0.3 扩展**不得**把 driftx 做成环境配置器、envx 或 whichx。

**`--probe-version` 缺省关（写死，不用 `--no-version`）**：conventions §1.2 规定布尔 flag 默认为 false，不成对 `--xxx` / `--no-xxx`（`--no-color` 除外）。因此本版不采用「缺省开探测 + `--no-version` 关掉」，也不另开豁免。未传 `--probe-version` 时行为与 v0.2 相同：只 `LookPath`，不 spawn；JSON 仍写出 `version` 字段且为 `null`（文档字段集相对 v0.2 多此键；缺省关探测时语义仍是「只 which」）。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一结果模型 |
| `-q, --quiet` | 只输出结果本身（见各子命令）。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式，向 **stderr** 写摘要（snapshot：主机名与时间；diff：变更的左右值） |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `--dry-run` | **仅 snapshot**：采集但不写文件。与 `diff` 同现时忽略（diff 不修改系统状态） |
| `--scope <token>` | **snapshot 与 diff**：采集/比较范围，取值 `path` / `tools` / `env`（§2.1.1） |
| `--probe-version` | **仅 snapshot**：对 `found=true` 的冻结工具只读 spawn 版本旗标（§2.1.2）。缺省 **关**。与 `diff` 同现时忽略（diff 只比较已写入的 `version`） |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `driftx 0.3.0` |

`--dry-run` 必须提供：snapshot 会写文件（conventions §1.2）。不成对 `--no-dry-run`。不成对 `--no-version`。

无 `-o` / `--output`（文件路径用位置参数）。

#### 2.1.1 `--scope`

取值只能是小写 `path`、`tools`、`env`（PATH 条目 / 冻结工具 which / 冻结环境变量名）。**不是** `--scope dotnet`，也不是自定义工具名或变量名。

解析：

- 可重复：`--scope path --scope tools`
- 可逗号分隔：`--scope path,tools`；逗号两侧空白忽略
- 可混用：`--scope path --scope env,tools`
- 重复 token 取并集；规范顺序恒为 `path`、`tools`、`env`（与输入顺序无关）
- **缺省**（未出现 `--scope`）等于三者全开，与 v0.1 快照文档形状兼容：`path` 为 PATH 非空条目，`tools` 10 项，`env` 16 项
- 未知 token（`foo`、`PATH`、`dotnet`）、解析后为空（`--scope ,`）→ `error.code="usage_error"`，退出码 **2**
- `--scope` 缺值 → pflag 用法错误，退出码 **2**

snapshot：只采集选中类。未选中的字段仍存在于文档中，值为空数组 `[]`（保持 `driftx.snapshot.v1` 字段集）。未选中类跳过对应 I/O（`tools` 关闭则不 `LookPath`、不 spawn 版本；`env` 关闭则不查冻结变量名；`path` 关闭则不拆 PATH）。元数据（`captured_at` / `os` / `arch` / `hostname` / `path_separator`）始终写入。

diff：只比较选中类。未选中类的差异**不计入** `identical`：`path` 关闭时 `path.equal=true` 且 `added`/`removed` 为空；`tools` / `env` 关闭时对应数组为 `[]`。`os` / `arch` **始终比较**（不属于 `--scope`）。

#### 2.1.2 `--probe-version` 与冻结版本旗标

缺省关。打开后，仅当 `--scope` 含 `tools` 且该条目 `LookPath` 成功（`found=true`）时，对 **LookPath 解析出的路径**（不是再 which 一次名字）只读 spawn 下表旗标。未找到：`found=false`、`path=null`、`version=null`，**不 spawn**。

旗标表写死（argv 不含程序名；本版不改、不接受自定义）：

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
- 子进程是 I/O。测试注入可执行夹具或短超时；禁止把 spawn 当纯函数。

### 2.2 子命令

#### `snapshot <file>` — 把本机一小撮环境写成 JSON 文件

采集当前进程所见的 PATH、冻结工具清单的 `LookPath`、冻结环境变量名（受 `--scope` 裁剪；`--probe-version` 时另 spawn 版本），写入 `<file>`。磁盘上的文件是 **快照文档**（§4.5），不是 CLI envelope。

```bash
driftx snapshot env.json
driftx --json snapshot env.json
driftx snapshot --scope path env.json
driftx snapshot --scope tools --probe-version env.json
```

规则：

- `<file>` 必需；恰好一个路径。Windows 上同时接受 `/` 与 `\`。
- 单独 `-`、空串、仅空白 → `error.code="invalid_path"`，退出码 **3**（本版不从 stdin 写快照）。
- 路径指向已有目录 → `error.code="not_a_file"`，退出码 **3**。
- 父目录不存在 → `error.code="not_found"`，退出码 **4**。
- 无权写入 → `error.code="permission_denied"`，退出码 **5**。
- 已有普通文件：**覆盖**（不交互）。覆盖是 I/O。
- `--dry-run`：仍采集并出报告，`written=false`，不创建/不覆盖文件。
- 缺少 `<file>`、多余位置参数、未知 flag、未知子命令、非法 `--scope` → 退出码 **2**。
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

读取两份 §4.5 文档，按结构化字段比较（不是逐行文本 diff；那是 diffline）。`--scope` 只影响比较集合，不改读入校验。`--probe-version` 忽略。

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
- 路径为空 / `-` / 指向目录 → `error.code="invalid_path"` 或 `not_a_file`，退出码 **3**。
- 文件不存在 → `error.code="not_found"`，退出码 **4**。
- 无权读取 → `error.code="permission_denied"`，退出码 **5**。
- 缺参 / 多余参数 / 未知 flag / 非法 `--scope` → 退出码 **2**。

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

### 2.3 stdin 批处理

本版 **不支持** `-` 从 stdin 读快照或批处理。见 §6。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。snapshot 会写文件（I/O）；测试在临时目录执行同名相对路径。

示例 1 — 采集本机一小撮环境：

```bash
driftx snapshot env.json
# → stdout: file / written true / os / path / tools / env 摘要
# → 退出码: 0
# → 写出 env.json（schema=driftx.snapshot.v1；tools 10 项、env 16 项；未 --probe-version 则 version=null）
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

`--json`、`--dry-run`、逗号分隔 `--scope path,tools`、非法 schema、缺文件、超时夹具用单测覆盖，不写入 `--help`。

### 2.5 冻结目录（v0.1 写死，v0.2/v0.3 不改名单）

工具名（`exec.LookPath`，10 个，顺序固定；仅 `--scope` 含 `tools` 时写入）：

`git` · `go` · `python` · `python3` · `node` · `dotnet` · `cmake` · `gcc` · `docker` · `pwsh`

环境变量名（16 个，不含 PATH——PATH 走专用 `path` 字段；顺序固定；仅 `--scope` 含 `env` 时写入）：

`PATHEXT` · `HOME` · `USERPROFILE` · `GOPATH` · `GOROOT` · `JAVA_HOME` · `PYTHONHOME` · `PYTHONPATH` · `NODE_PATH` · `DOTNET_ROOT` · `TEMP` · `TMP` · `SHELL` · `COMSPEC` · `USER` · `USERNAME`

PATH：`LookupEnv("PATH")` 后按 `os.PathListSeparator` 硬拆（Windows `;`，Unix `:`）。本版 **不做** envx 的引号内分号规则；与 `filepath.SplitList` 对齐，空段跳过。

版本旗标见 §2.1.2。未找到的工具 `found=false` 且 `path=null` 且 `version=null`。未设置的变量 `set=false` 且 `value=null`；已设置但值为空串算 set。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**检查语义（写死）**：`diff` 回答「两份快照在比较集合内是否相同」。比较集合 = `os`/`arch` + `--scope` 选中类。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 / 结果为是 | snapshot 已采集（dry-run 未写盘也算成功；个别工具版本探测失败仍算成功）；diff 无差异 |
| 1 | 一般性失败 / 结果为否 | diff 有差异 |
| 2 | 用法错误 | 未知子命令、未知 flag、缺参数、多余参数、非法 `--scope` |
| 3 | 输入无效 | 空路径、`-`、目标是目录、非法 JSON、错误 schema |
| 4 | 资源不存在 | 快照文件或父目录不存在 |
| 5 | 权限不足 | 读/写被拒绝 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（单工具版本探测超时不提升为命令 124） |

本版实际可能出现的退出码：**0、1、2、3、4、5**。退出码 124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。子命令式：`command` 为 `"snapshot"` 或 `"diff"`；尚未识别子命令时为 `"driftx"`。

成功 snapshot（`driftx --json snapshot env.json`，未探测版本）：

```json
{
  "tool": "driftx",
  "version": "0.3.0",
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
  "version": "0.3.0",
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

### 4.2 各子命令 result schema

| 子命令 | result 字段 |
|--------|-------------|
| `snapshot` | `file`（非空）、`written`、`dry_run`、`scope`（规范序非空数组）、`path_count`、`tools_found`、`tools_total`、`env_set`、`env_total`、`snapshot`（完整文档，非空） |
| `diff` | `left`、`right`、`identical`、`scope`、`os_changed`、`arch_changed`、`path.{equal,reordered,removed,added}`、`tools[]`、`env[]` |

`scope` 恒为 `path` / `tools` / `env` 的子集，规范顺序，至少一项。缺省为三者全开。

`tools[]` / `env[]` 无变更时为 `[]`（不用 null）。`change` 取值：`only_left` · `only_right` · `changed`。`left`/`right` 在缺失一侧为 `null`。

人类轨与 `--json` 同源，均渲染同一 `SnapshotReport` / `DiffReport`。

### 4.3 错误码（error.code）

`usage_error` · `invalid_path` · `not_a_file` · `invalid_snapshot` · `not_found` · `permission_denied` · `not_identical`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `usage_error` | 2 | 未知子命令 / 未知 flag / 缺参 / 多余参数 / 非法 `--scope` |
| `invalid_path` | 3 | 空路径、仅空白、单独 `-` |
| `not_a_file` | 3 | 路径是目录 |
| `invalid_snapshot` | 3 | 非法 JSON、错误 schema、缺字段 |
| `not_found` | 4 | 文件或父目录不存在 |
| `permission_denied` | 5 | 读/写权限不足 |
| `not_identical` | 1 | diff 有差异（与 result 同时出现） |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 摘要块；`-q` 时 snapshot 一行路径、diff 无差异为空 | `-v` 摘要；版本探测警告；用法/输入错误 |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |

颜色仅用于人类轨；不依赖颜色传达唯一信息。

### 4.5 磁盘快照文档（schema `driftx.snapshot.v1`）

UTF-8 JSON，缩进 2 空格，`SetEscapeHTML(false)`。这是跨机器搬运的文件，**不含** CLI envelope。**不含** `scope` 字段（范围只存在于 CLI 报告）。schema 仍为 `v1`：`tools[]` 增加 `version`（可选；旧文件缺该键视为 `null`）。

| 字段 | 说明 |
|------|------|
| `schema` | 恒为 `driftx.snapshot.v1` |
| `captured_at` | UTC RFC3339；diff **忽略** |
| `os` / `arch` | `runtime.GOOS` / `GOARCH`；diff **计入** |
| `hostname` | 采集失败则为 `""`；diff **忽略** |
| `path_separator` | `";"` 或 `":"` |
| `path` | PATH 非空条目数组；`--scope` 不含 `path` 时为 `[]` |
| `tools` | 冻结 10 项，每项 `name`/`found`/`path`/`version`；不含 `tools` 时为 `[]` |
| `env` | 冻结 16 项，每项 `name`/`set`/`value`；不含 `env` 时为 `[]` |

`tools[].version`：探测成功为首行字符串；未找到、未探测、超时、非零、空输出均为 `null`。读入时剥 UTF-8 BOM；LF / CRLF 均可。非法 UTF-8 → `invalid_snapshot`。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 路径参数在 Windows 上同时接受 `/` 与 `\`。
- PATH / 工具路径比较：Windows 忽略大小写，并把 `/` 与 `\` 视为相同；去尾部分隔符，但保留 `C:` 与 `C:\` 的区别。Unix 大小写敏感、不转换分隔符。
- `LookPath` 使用当前进程 PATH（Windows 含 PATHEXT）。这是进程 I/O，测试须注入探针或实建临时 PATH，禁止把 which 当纯函数。
- 版本 spawn 使用 LookPath 得到的绝对路径 + 冻结 argv，超时 1s。测试须注入夹具或短超时，禁止把 spawn 当纯函数。
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：Windows `/` 与 `\` 的 PATH 条目在 diff 中视为相同；Unix 冒号拆分；CRLF 快照文件可被读取。
- 交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 `apply` / `plan` / `verify` / `resolve`（早期方案后续阶段；本版明确不是配置器）。
- ❌ 不做注册表、VS 工作负载、证书、Windows 服务、文件版本清单。
- ❌ 不做 `--scope dotnet`、任意自定义 scope 名。
- ❌ 不做自定义工具/变量清单、`-o/--output`、stdin 批处理。
- ❌ 不做单变量查询（那是 envx）；不做命令解析全家桶（那是 whichx）。
- ❌ 不做逐行文本 diff（那是 diffline）。
- ❌ 不做 man / completion（本版仅 `--help`）。
- ❌ 不改 envx / whichx 行为与 golden。
- ❌ 不调用 envx / whichx 二进制。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数、`--scope` StringArray） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 urlx / sizex 等同一解析器；Cobra 过重。**本阶段不改 go.mod** | N/A |
| `os/exec.LookPath` | 常见工具 which | 标准库 | 自写 PATH 扫描；调用 whichx | 用户指定不改 whichx；LookPath 是 OS which | N/A |
| `os/exec.CommandContext` | 只读 spawn 版本旗标 | 标准库 | 调 whichx；解析文件版本资源 | 子进程是 I/O；1s 超时；不引入新 module | N/A |
| `encoding/json` | 快照文件与机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 urlx | N/A |

不引入 Cobra。不抽跨工具共享库。不依赖 envx/whichx 二进制。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.3 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 改 | 追加 `--scope tools --probe-version`；`--version` 期望改为 `0.3.0` |
| `.github/workflows/release-go.yml` | 不改 | `driftx-v*` 已覆盖 |
| `README.md` | 改 | 工具状态表 driftx 行改为 v0.3.0 |
| `docs/conventions.md` | 不改 | 不扩写全局规范；`--probe-version` 缺省关以遵守 §1.2 |
| `samples/generate.ps1` | 不改 | 快照是本机 I/O，不新增夹具 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/driftx` |

不改 envx / whichx / urlx / sizex / logx / portcheck 行为与 golden。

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

- 版本 `0.3.0`，独立附注标签 `driftx-v0.3.0`。不覆盖 `driftx-v0.2.0`。
- `-V/--version` 输出 `driftx 0.3.0`。
- 项目位置：`xutils-go/cmd/driftx/` + `xutils-go/internal/driftx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 urlx：`cli` 装配 pflag / 颜色 / 调度；`core` 产出 `SnapshotReport` / `DiffReport`；`output` 只渲染。采集通过可注入 `Probe`（LookupEnv / LookPath / VersionOf / Now / Hostname / GOOS / 分隔符）。
- PATH 拆分与路径规范化、`--scope` 解析为纯函数并单测；`LookPath`、版本 spawn、写文件、时钟为 I/O。`--scope` 关闭 `tools` 或未 `--probe-version` 时测试探针不得被 spawn。
- 命令级：进程内 `cli.Run`；人类轨与 `--json` 双覆盖。版本探测用 testdata 夹具覆盖成功首行 / stderr 首行 / 非零 / 超时。
- `--help` 五条示例均有对应测试（临时目录 + 真实采集）。逗号分隔与重复 `--scope` 用单测覆盖。
- 跨平台显式用例：Windows `/` `\` PATH 条目视为相同；Unix 冒号拆分；CRLF JSON 可读；空值 vs 未设置。
- 交叉点（最小）：见 §7.2。

## 10. v0.3 范围冻结

本版只交付 §2.0「v0.3」行：`--probe-version` + 冻结版本旗标表 + `tools[].version`。apply/plan、注册表、VS 工作负载、证书、resolve、自定义清单、调用 envx/whichx 不得以「顺便」名义进入本版。
