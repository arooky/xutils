# logx — 文本日志事件抽取器

> 状态：v0.3 本版定稿 · 技术栈：Go · 版本目标：0.3.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线 · 日期：2026-09-18
> logx 是 Go 项目（`xutils-go/`）的第十个工具。落地路径：`cmd/logx` + `internal/logx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。早期方案中的 ingest / Event Log / SQL / Nginx / AI explain 全部降为非目标；v0.1 读一份文本日志抽事件；v0.2 升格多文件按时间戳合并；**v0.3 升格相对时间窗**：`--since` / `--until` 除绝对时刻外接受 `10m` / `1h30m` / `500ms`。

## 1. 一句话定位

logx 读 **≥1 份**文本日志，抽出带时间戳与级别的事件，可按最低级别或时间窗（绝对时刻或相对「现在」的 duration）过滤后打**一条**时间线；多文件按时间戳合并。**不是 ELK**，不做 Windows Event Log ingest、不做 SQL/Nginx 专用解析、不做 AI explain。

核心边界（防止功能膨胀）：

- 只做「读这些文本 → 抽事件 → 过滤 → 一条时间线」，不建索引、不跨文件关联（除按时间戳合并）、不写回。
- 通用启发式解析（行首时间戳 + 级别词），不是某种日志格式的完整 parser。
- 读文件是 I/O，不得把文件系统当成纯函数。墙钟也是 I/O：相对窗以一次运行开始时冻结的 now 计算；解析与过滤在给定 now 后是纯函数，测试必须注入时钟，禁止把 `time.Now` 当纯函数。
- 输入必须由用户显式给出 ≥1 个路径（或单独 `-` 表示整份 stdin）；不做目录递归、不做 `--follow`。

### 1.1 与 linex / encx 的分界

| | logx | linex | encx |
|--|------|-------|------|
| 动作 | 抽事件并打时间线 | 数行（总行/空行/非空/最长行） | 检查/转换编码与换行 |
| 输入 | ≥1 份文本日志 | 文件 / 目录 / stdin | 文本文件 |
| 输出 | 事件时间线 | 行统计摘要 | 编码/换行报告 |
| 读什么 | 文件或 stdin（I/O） | 文件/目录/stdin（I/O） | 文件（I/O） |

「这些日志里发生了什么」用 logx；「这份文本有多少行」用 linex；「这份文件是什么编码」用 encx。

### 1.2 对标与取舍

| 工具 | 核心能力 | logx 采纳 | logx 不采纳 |
|------|----------|-----------|-------------|
| 早期方案 `logx ingest/query/correlate/explain` | 多来源统一事件 | 抽事件 + 级别/时间窗 + 多文件按时间戳合并成一条时间线 | Event Log / SQL / Nginx ingest、query 语言、correlate、AI explain |
| `grep -E 'ERROR'` | 按关键字过滤行 | 识别级别词并按最低级别过滤 | 任意正则、上下文 `-A/-B` |
| ELK / Loki | 索引与检索 | 无 | 服务端、索引、仪表盘 |

入口形态（conventions §1.1）：只有一个核心动作——「抽这些日志的事件并打一条时间线」，故 **平坦式**（无子命令）。`<file>...` 是名词参数，`--level` / `--since` / `--until` 只修饰过滤。

## 2. 命令面

```
logx [选项] <file>...
```

`command` 字段恒等于工具名 `logx`（对齐 sizex / urlx / recentx 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| `<file>...`（≥1） | 普通文件路径；或**单独一个** `-` 表示把 stdin **整份**当作日志 |
| 缺省 | 用法错误（退出码 **2**） |
| `-` 与路径混用，或多个 `-` | 用法错误（退出码 **2**） |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1 | 读一份文本；抽时间戳/级别/消息；`--level` / `--since` / `--until`；双轨时间线 | 已发布 `logx-v0.1.0` |
| v0.2 | 接受多个文件路径（≥1）；按时间戳合并成一条时间线；JSON 标明每条事件的 `path` | 已发布 `logx-v0.2.0` |
| **v0.3（本版）** | `--since` / `--until` 除绝对时刻外，接受相对窗 `10m` / `1h30m` / `500ms`（相对冻结的 now 往回或往前） | 本标签交付 |
| v0.4+（仅记录不实现） | follow/`-f`、JSONL 流、专用 parser、目录递归 | 见 §6 |

v0.3 兼容：不传相对窗时，绝对时间语法、过滤规则、人类轨布局、JSON 字段与 v0.2 相同（envelope `version` 升为 `0.3.0`）。后续扩展**不得**把 logx 做成 ELK 或 linex。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `LogReport` |
| `-q, --quiet` | 只输出结果本身：每行一条事件的 `message`；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出 `paths` / `scanned` / `matched` 摘要；`-vv` 追加过滤条件 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.5；本版 4 条） |
| `-V, --version` | 版本，输出 `logx 0.3.0` |

**不提供 `--dry-run`**：logx 只读，不修改系统状态；`--dry-run` 无意义、不实现。

### 2.2 工具专有选项

| Flag | 说明 |
|------|------|
| `--level <name>` | 最低级别（含）。合法值（大小写不敏感）：`trace`、`debug`、`info`、`warn`（`warning`）、`error`（`err`）、`fatal`（`critical`、`panic`）。未给出则不过滤级别。 |
| `--since <time>` | 时间窗下界（含）。绝对时刻或相对 duration。见 §2.3。未给出则无下界。 |
| `--until <time>` | 时间窗上界（含）。绝对时刻或相对 duration。见 §2.3。未给出则无上界。 |

非法 `--level` / `--since` / `--until`，或 `--since` 晚于 `--until` → `error.code="invalid_input"`，退出码 **3**。

### 2.3 解析与过滤规则

输入来源：

- 给出文件路径：按文件读取；Windows 上路径同时接受 `/` 与 `\`
- 参数为单独一个 `-`：从 stdin 读取整个流；报告里 `path` / `paths` / `events[].path` 为 `"-"`
- **要么全是普通路径，要么单独一个 `-`**。`-` 与路径混用、或多个 `-` → `error.code="usage_error"`，退出码 **2**
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag；真实文件名以 `-` 开头时请写 `./-file`
- 空路径字符串 → 退出码 **3**
- 路径是目录或其他非普通文件 → `error.code="not_a_file"`，退出码 **3**
- 路径不存在 → `error.code="not_found"`，退出码 **4**
- 无权读取 → `error.code="permission_denied"`，退出码 **5**
- 含 `NUL` → `error.code="binary_file"`，退出码 **3**
- 非法 UTF-8 → `error.code="invalid_encoding"`，退出码 **3**
- 多文件遇错按 argv **fail-fast**（第一个失败的路径决定退出码；`result=null`），不做部分成功

编码与换行：

- 输入按 **UTF-8** 处理；UTF-8 BOM 可接受并剥离后再解析
- 换行识别 `LF` / `CRLF` / 单独 `CR`；行号 1-based，按**该文件**切分后的物理行计数（含空行）
- **空行**（去掉换行后长度为 0）不产生事件，但仍占用行号
- 无结尾换行的最后一行仍计入

事件抽取（每条非空行一个事件；**续行作用域不跨文件**）：

1. 行首匹配时间戳则写入 `timestamp`（JSON 为 RFC3339Nano 字符串）。支持：
   - RFC3339 / RFC3339Nano（含 `Z` 与 `±HH:MM`）
   - `YYYY-MM-DD HH:MM:SS[.frac]`，可选 `Z` / `±HH:MM`
   - `YYYY/MM/DD HH:MM:SS[.frac]`
   - 带 `T` 但无时区的形式
   - **无时区的时间戳一律按 UTC 解释**（不读本机时区，避免测试与跨平台漂移）
2. 在去掉时间戳后的剩余文本中识别**第一个**级别词（大小写不敏感）：`TRACE`、`DEBUG`、`INFO`、`WARN`/`WARNING`、`ERR`/`ERROR`、`FATAL`、`CRITICAL`、`PANIC`。可带 `[]` 或紧跟 `:`。规范化为 `trace` / `debug` / `info` / `warn` / `error` / `fatal`。未识别则为 `unknown`。
3. `message` 为去掉行首时间戳与该级别词（含包裹的 `[]` / 紧跟的 `:`）后的剩余文本，两端空白修剪。
4. `raw` 为去掉换行后的原始行（保留行内空白）。
5. **续行**：行首为空白（space / tab）且存在**同一文件**上一条事件时，继承上一条的时间戳与级别；`message` 为整行去掉换行后原样（保留缩进）。用于堆栈之类续行，不是完整 stack 解析器。
6. 无时间戳且非续行：`timestamp` 为 `null`，仍可识别级别。
7. 每条事件带 `path`：用户给出的该文件路径，或 stdin 的 `"-"`。

合并顺序：

- **单文件（N=1）**：顺序与文件一致，**不**按时间重排（v0.1 兼容）。
- **多文件（N≥2）**：每文件独立抽取并过滤后，按时间戳合并成一条时间线。排序键：有时间戳升序；无时间戳排在全部有戳事件之后；同分按 **参数顺序** 再按 **行号**。

级别序（低 → 高）：`trace < debug < info < warn < error < fatal`。`--level warn` 保留 `warn` 及以上。

时间窗：

- **绝对字面量**（与 v0.2 相同）：RFC3339 / RFC3339Nano；`YYYY-MM-DD HH:MM:SS`；`YYYY-MM-DD`（`--since` 为当日 UTC 00:00:00，`--until` 为当日 UTC 23:59:59.999999999）。无时区按 UTC。先按绝对语法解析，失败再试相对窗。
- **相对窗**（v0.3）：Go `time.ParseDuration`（与 waitx / retryx 相同），如 `10m`、`1h30m`、`500ms`。必须 **> 0**；`0`、负值、无单位纯数字、`10min`、`10 minutes` → `invalid_input`，退出码 **3**。
  - `--since <duration>` = 冻结的 now **减去**该 duration（从现在往回，含端点）。
  - `--until <duration>` = 冻结的 now **加上**该 duration（从现在往前，含端点）。
  - 可与绝对字面量混用。JSON `since` / `until` 仍为解析后的 RFC3339Nano 绝对时刻（不回显 `10m`）。
- **now**：进入命令动作时冻结一次。墙钟是 I/O；`ParseFilter` 接收注入的 now，自身不调用 `time.Now`。
- 比较按绝对时刻；下界、上界均**含**端点。
- 给出任一时窗选项时：无时间戳（且未继承）的事件**丢弃**。
- 给出 `--level` 时：`unknown` 级别**丢弃**（续行继承后不再是 `unknown` 则按继承级别判断）。

过滤后 `matched=0` 仍是成功（空时间线），退出码 **0**。logx 是抽取器不是检查器：有没有 ERROR 不改变退出码；脚本请读 JSON 的 `matched`。`scanned` / `matched` 为全输入合计。

失败场景：

- 未知 flag / 缺参数 / `-` 与路径混用或多个 `-` → 退出码 **2**（解析期；`--json` 未成功进入命令动作时仍尽量给 envelope）
- `--level` / `--since` / `--until` 非法或时间窗倒置 → `invalid_input`，退出码 **3**

### 2.4 stdin

`-` 表示把 stdin **整份**当作一份日志。规则：要么全是普通路径，要么单独一个 `-`。本版 **不做**逐行路径批处理。从 stdin 读路径列表见 §6。

### 2.5 示例即契约（`--help` 内嵌，每条都有对应测试）

夹具由 `samples/generate.ps1` 幂等生成。契约是命令行、字段形状与退出码。

示例 1 — 人类轨时间线：

```bash
logx samples/fixtures/logx/app.log
# → stdout: 每行 timestamp<TAB>level<TAB>message
# → 退出码: 0
```

示例 2 — 按最低级别过滤并输出 JSON：

```bash
logx --level error --json samples/fixtures/logx/app.log
# → stdout: 单个 JSON envelope，ok=true，result.matched 为 ERROR 及以上（含继承续行）
# → 退出码: 0
```

示例 3 — 多文件按时间戳合并：

```bash
logx --json samples/fixtures/logx/app.log samples/fixtures/logx/worker.log
# → stdout: 单个 JSON envelope；events 按时间戳交错；每条 events[].path 标明来源
# → 退出码: 0
```

示例 4 — 相对时间窗（最近 10 分钟）：

```bash
logx --since 10m --json samples/fixtures/logx/recent.log
# → stdout: 单个 JSON envelope；只保留冻结 now 往回 10 分钟内（含）的事件
# → 退出码: 0
```

`recent.log` 由 `samples/generate.ps1` 按「现在」写入近期时间戳。命令级测试注入时钟，不把墙钟当纯函数。CRLF、无时区时间戳按 UTC、非法 UTF-8、缺失路径、`-` 混用、非法相对窗用单测覆盖，不写入 `--help`。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 读完并输出时间线（含 0 条命中） |
| 1 | 一般性失败 / 结果为否 | 打开或读取时发生非 4/5 的 I/O 错误 |
| 2 | 用法错误 | 未知 flag、缺参数、`-` 与路径混用、多个 `-` |
| 3 | 输入无效 | 空路径、非普通文件、非法 UTF-8、含 NUL、非法 `--level`/`--since`/`--until`、时间窗倒置 |
| 4 | 资源不存在 | 文件不存在（多文件 fail-fast：第一个不存在的路径） |
| 5 | 权限不足 | 无权读取该文件 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.3 无超时控制，不会出现） |

v0.3 实际可能出现的退出码：**0、1、2、3、4、5**。退出码 124 预留不出现。退出码表相对 v0.2 **无变化**。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"logx"`。

成功（`logx --level error --json samples/fixtures/logx/app.log` 形态；相对 v0.2 只升 `version`，字段形状不变）：

```json
{
  "tool": "logx",
  "version": "0.3.0",
  "command": "logx",
  "ok": true,
  "result": {
    "path": "samples/fixtures/logx/app.log",
    "paths": ["samples/fixtures/logx/app.log"],
    "scanned": 6,
    "matched": 2,
    "level": "error",
    "since": null,
    "until": null,
    "events": [
      {
        "path": "samples/fixtures/logx/app.log",
        "line": 3,
        "timestamp": "2026-07-27T17:30:15.291+08:00",
        "level": "error",
        "message": "connection refused",
        "raw": "2026-07-27T17:30:15.291+08:00 [ERROR] connection refused"
      },
      {
        "path": "samples/fixtures/logx/app.log",
        "line": 4,
        "timestamp": "2026-07-27T17:30:15.291+08:00",
        "level": "error",
        "message": "    at Worker.Run line 42",
        "raw": "    at Worker.Run line 42"
      }
    ]
  },
  "error": null
}
```

文件不存在：

```json
{
  "tool": "logx",
  "version": "0.3.0",
  "command": "logx",
  "ok": false,
  "result": null,
  "error": {
    "code": "not_found",
    "message": "路径不存在：'missing.log'"
  }
}
```

用法错误：`result` 为 `null`，`error.code` 为 `usage_error`。

未给出 `--level` 时 `result.level` 为 `null`；未给出 `--since` / `--until` 时对应字段为 `null`。`events` 永不缺省，无命中为 `[]`。`paths` 永不缺省，长度 ≥1。

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `LogReport`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `path` | string | 非空 | 第一个用户给出的路径，或 stdin 的 `"-"`（v0.1 兼容） |
| `paths` | string[] | 非空数组 | 用户给出的全部路径（argv 顺序；stdin 为 `["-"]`） |
| `scanned` | int | 否 | 抽取出的事件数（过滤前，不含空行；全输入合计） |
| `matched` | int | 否 | 过滤后事件数，等于 `events.length` |
| `level` | string | 未指定时 `null` | 规范化后的最低级别 |
| `since` | string | 未指定时 `null` | 规范化后的 RFC3339Nano 下界（相对窗已折算成绝对时刻） |
| `until` | string | 未指定时 `null` | 规范化后的 RFC3339Nano 上界（相对窗已折算成绝对时刻） |
| `events` | object[] | 非空数组（可空元素） | 过滤后的事件（单文件：文件顺序；多文件：按时间戳合并） |
| `events[].path` | string | 非空 | 该事件来源（用户给出的路径或 `"-"`） |
| `events[].line` | int | 否 | 1-based 物理行号（相对该文件） |
| `events[].timestamp` | string | 无时间戳时 `null` | RFC3339Nano |
| `events[].level` | string | 否 | 规范化级别或 `unknown` |
| `events[].message` | string | 可空串 | 去掉时间戳与级别词后的文本 |
| `events[].raw` | string | 否 | 原始行（无换行） |

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `invalid_encoding` · `binary_file` · `not_a_file` · `not_found` · `permission_denied` · `io_error`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `usage_error` | 2 | 未知 flag / 缺参数 / `-` 与路径混用 / 多个 `-` |
| `invalid_input` | 3 | 空路径、非法 `--level`/`--since`/`--until`、时间窗倒置 |
| `invalid_encoding` | 3 | 非法 UTF-8 |
| `binary_file` | 3 | 含 `NUL` |
| `not_a_file` | 3 | 目录或其他非普通文件 |
| `not_found` | 4 | 路径不存在 |
| `permission_denied` | 5 | 无权读取 |
| `io_error` | 1 | 其它读失败 |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 单文件：每行 `timestamp<TAB>level<TAB>message`。多文件：每行 `path<TAB>timestamp<TAB>level<TAB>message`。无时间戳或 `unknown` 级别处写 `-`；`-q` 时每行仅 `message` | `-v`/`-vv` 摘要；用法/输入错误 |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |

颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。人类轨 stdout 不用颜色（管道友好）。

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径。
- 所有文本按 UTF-8 处理（conventions §4）；UTF-8 BOM 可接受。
- 换行风格只影响切分，不报告 LF/CRLF（那是 encx 的领域）。
- 无时区时间戳按 UTC；不读取本机时区。
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：CRLF 与 LF 抽出相同事件；UTF-8 中文消息；Windows 路径 `/` 与 `\`。
- 读文件与墙钟都是 I/O。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 Windows Event Log / ETW ingest。
- ❌ 不做 SQL Server ERRORLOG、Nginx、Tomcat 专用解析。
- ❌ 不做 `query` 语言、`correlate`、`explain`（含任何 AI 解释）。
- ❌ 不做目录递归、索引、服务端。
- ❌ 不做行统计（那是 linex）、不做编码探测或转码（那是 encx）。
- ❌ 不做任意正则过滤、`-A/-B` 上下文、`--follow`/`-f`。
- ❌ 不做 JSONL 流。
- ❌ 不在 core 里直接调用 `time.Now`（相对窗的 now 由 CLI 注入）。
- ❌ 不做从 stdin 逐行读路径列表、配置文件、man 页、shell 补全（本版仅 `--help`）。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。
- ❌ 不改 linex / encx 行为与 golden。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / urlx / recentx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `regexp` / `time` / `unicode/utf8` | 行首时间戳与级别词、时刻比较、UTF-8 校验 | 标准库 | 自写扫描 | 用户指定优先标准库 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 urlx / dnsx | N/A |
| `sort` | 多文件按时间戳稳定排序 | 标准库 | — | 用户指定优先标准库 | N/A |

不引入 Cobra。不把解析抽成跨工具共享库。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.3 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 改 | 版本断言 `0.3.0`；追加 `--since 10m`（夹具时间戳相对「现在」可控） |
| `.github/workflows/release-go.yml` | 不改 | `logx-v*` 已覆盖 |
| `samples/generate.ps1` | 改 | 增加 `logx/recent.log`（相对生成时刻的时间戳，供示例 4） |
| `README.md` | 改 | 工具状态表 logx 行改为 v0.3.0 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/logx` |
| linex | 不改 | 不改行为与 golden |

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。复用 `release-go.yml`（`logx-v*` 已覆盖，本版不改 workflow）。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/logx.exe ./cmd/logx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/logx     ./cmd/logx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/logx     ./cmd/logx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `logx.exe` |
| `linux-x64` / `osx-arm64` | `logx` |

- 版本 `0.3.0`，独立附注标签 `logx-v0.3.0`。
- `-V/--version` 输出 `logx 0.3.0`。
- 项目位置：`xutils-go/cmd/logx/` + `xutils-go/internal/logx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 urlx / recentx：`cli` 装配 pflag / 颜色 / 调度；`core` 的行解析与过滤纯函数化，读文件隔离在 Load；`output` 只渲染 `LogReport`。
- 核心单测：RFC3339、空格分隔无时区按 UTC、`[ERROR]` / `WARNING` 别名、续行继承、CRLF=LF、UTF-8 中文、`--level`、`--since`/`--until`、无时间戳在时窗下丢弃、空文件 0 事件。
- v0.2：多文件交错合并序、单文件不重排、`events[].path`、`-` 与路径混用退出 2、fail-fast 缺失路径 4。
- v0.3：相对窗 `10m` / `1h30m` / `500ms`；`--since` 往回、`--until` 往前；与绝对混用；`0`/负值/非法 duration 退出 3；**全部注入时钟**，禁止在测试里依赖真实 `time.Now` 的墙钟。
- 命令级：进程内 `cli.Run`（生产读一次墙钟后注入）；人类轨与 `--json` 双覆盖；缺失路径 4。相对窗命令级测试走 `RunAt`。
- `--help` 四条示例均有对应测试。
- 跨平台显式用例：CRLF、UTF-8 中文、Windows `/` 与 `\`。
- I/O 测试用临时文件 / 注入 reader / 注入时钟，不把文件系统或墙钟当纯函数。

## 10. v0.3 范围冻结

本版只交付 §2.0「v0.3（本版）」行。Event Log、专用解析器、query 语言、AI explain、`--follow`、目录递归、JSONL 流不得以「顺便」名义进入本版。
