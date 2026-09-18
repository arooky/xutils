# emptyx — 空文件与空目录检查器

> 状态：v0.2 本版定稿 · 技术栈：Go · 版本目标：0.2.0 · 日期：2026-09-18
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 分期依据：v0.1 已发布只读列出零字节文件与空目录。v0.2 只做 **`--kind file|dir`**（可重复或逗号）。缺省等于两者都列出，与 v0.1 兼容。不做 `--remove`（即便带 `--dry-run` 也不做）、`--max-depth`、`--exclude`、`-L`。
> emptyx 是 Go 项目（`xutils-go/`）的第六个工具，与 waitx / retryx / sizex / portcheck / dnsx 同线。落地路径：`cmd/emptyx` + `internal/emptyx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。`release-go.yml` 的 `emptyx-v*` 已覆盖。

## 1. 一句话定位

emptyx 检查用户指定路径下的**零字节文件**与**空目录**并列出；**默认只读、不删除**。v0.2 起可用 `--kind` 只列出其中一类。

核心边界（防止功能膨胀）：

- 只报告「空」，不统计体积（那是 sizex）、不读文本做行统计（那是 linex）。
- 只区分零字节普通文件与空目录；不做 `--remove`，不做 deep-empty 全家桶。
- 文件系统是 I/O，不是纯函数；测试用 `t.TempDir()` 实建树，禁止把遍历当成纯计算。

### 1.1 与 sizex / linex 的分界

| | emptyx | sizex | linex |
|--|--------|-------|-------|
| 动作 | 列出空项 | 统计体积 | 统计文本行 |
| 读内容 | 不读（只看 `Size()` / `ReadDir`） | 不读内容，累加字节 | 读文本分行 |
| 「空」 | 零字节文件 / 无目录项的目录 | `0 B` 仍是体积结果 | 空行 = 空白行，不是空文件 |
| 删除 | 不做 | 只读 | 只读 |

脚本里「这里有哪些空文件/空目录」用 emptyx；「这块占多少字节」用 sizex；「有多少行」用 linex。

### 1.2 对标与取舍

| 工具 | 核心能力 | emptyx 采纳 | emptyx 不采纳 |
|------|----------|-------------|---------------|
| `find -empty` | 列出空文件与空目录 | 只读列出、递归、不跟随链接 | `-delete`、谓词组合、`-depth` 全家桶 |
| `rmdir` | 删除空目录 | 空目录判定（无目录项） | 任何删除 |
| GNU `find -empty` 对目录 | 目录无条目即为空 | 同左 | 把「只含空文件的目录」也当空（deep-empty） |

入口形态（conventions §1.1）：只有一个核心动作——「列出指定路径下的空项」，故 **平坦式**（无子命令）。`path` 是名词参数；`--kind` 是修饰。

## 2. 命令面

```
emptyx [选项] [路径...]
```

`command` 字段恒等于工具名 `emptyx`（对齐 sizex / dnsx / linex 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| `[路径...]` | 0 个时默认当前目录 `.`；可多个；UTF-8；Windows 同时接受 `/` 与 `\` |
| 空字符串 / 仅空白 | 输入无效（退出码 **3**），不发起遍历 |

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 递归列出零字节文件与空目录；多路径；JSON 机器轨；不跟随链接 | 最小可用集；已实现、合入 master 并以 `emptyx-v0.1.0` 打标签发布 |
| **v0.2（本版）** | `--kind file\|dir`：可重复或逗号分隔；缺省等于两者都列出 | 本文档定稿范围；不传 `--kind` 时列出行为与 v0.1 相同（envelope `version` 升为 `0.2.0`，不新增 result 字段） |
| v0.3+（扩展，仅记录不实现） | `--max-depth`、`--exclude`、`--remove`（必须 `--dry-run` 可测）、`-L/--follow` | 见 §6 |

v0.2 兼容说明：不传 `--kind` 时，扫描规则、人类轨 `kind<TAB>path`、`-q` 仅路径、JSON `result` 字段集合与 v0.1 相同。后续扩展**不得**把 `--remove` 做成无 `--dry-run` 的删除。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `EmptyReport` |
| `-q, --quiet` | 只输出结果本身：stdout 每行一个路径；抑制 stderr 详细信息；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出遍历摘要（访问文件/目录数、跳过的链接、空项计数）；`-vv` 追加每个跳过的链接路径；**stdout 结果轨不受 verbose 影响** |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `--kind <token>` | 只列出指定种类（§2.1.1） |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `emptyx 0.2.0` |

**不提供 `--dry-run`**：emptyx 默认不修改系统状态，扫描是只读遍历；`--dry-run` 无意义、不实现。本版也不做 `--remove`，因此没有「先 dry-run 再删」的路径。

### 2.1.1 `--kind`（v0.2）

取值只能是小写 `file`、`dir`（与 JSON `items[].kind` 相同）。**不是** `FILE`、`files`、`directory`。

- 可重复：`--kind file --kind dir`
- 可逗号分隔：`--kind file,dir`；逗号两侧空白忽略
- 可混用：`--kind file --kind dir,file`
- 重复 token 去重（并集）：`--kind file --kind file` 等于只开 `file`
- **缺省**（未出现 `--kind`）等于两者都开，与 v0.1 列出行为兼容
- 未知 token（`foo`、`FILE`、`files`）、解析后为空（`--kind ,`）→ `error.code="usage_error"`，退出码 **2**
- `--kind` 缺值 → pflag 用法错误，退出码 **2**

过滤发生在写入 `items` 时：仍做完整只读遍历（空目录判定需要看子项），未选中的 kind 不进入 `items`。随后按 `items` 重算 `empty_files` / `empty_dirs`，与人类轨同源。`--kind file` 时 `empty_dirs=0` 且不输出 dir 行；`--kind dir` 时 `empty_files=0` 且不输出 file 行。

`--verbose` 的 `visited files/dirs` 仍是整棵树的访问计数，不受 `--kind` 裁剪；`empty_files` / `empty_dirs` 与结果轨一致。

### 2.2 扫描规则

「空」的定义（写死）：

- **空文件**：`Lstat` 后为普通文件且 `Size()==0`。不打开、不读内容。仅含空白或换行的文件字节数 > 0，**不是**空文件。
- **空目录**：`ReadDir` 返回的目录项数量为 **0**（Go 的 `ReadDir` 不含 `.` / `..`）。目录里只要有任意条目（含空文件、子目录、链接）就**不是**空目录——「只含空文件的目录」是 deep-empty，本版不做。
- 顶层路径本身若是空目录或零字节文件，列入结果（仍受 `--kind` 过滤）。
- 顶层路径是非空目录时，递归其子树，**不**把该顶层目录自身报成空。

链接与重解析点：

- **不跟随**符号链接 / junction / 其它重解析点：不进入、不把链接本身报成空文件或空目录。
- Windows：凡带 `FILE_ATTRIBUTE_REPARSE_POINT` 的项一律跳过（不复制 sizex 的 ReparseTag 精判）。
- Unix：`ModeSymlink` 跳过。
- 被跳过的链接仍占用父目录的一个目录项，因此父目录不是空目录。

其它：

- 设备文件、socket 等非普通文件、非目录：跳过，不报为空项。
- 多路径：分别扫描后合并；按展示路径 **Ordinal** 稳定排序；同一规范化绝对路径只保留首次（Windows 比较时忽略大小写）。
- 先对全部顶层路径做 `Lstat`：任一不存在 → 退出码 **4**（不遍历）；任一顶层无权限 → 退出码 **5**（不遍历）。
- 深层遍历出错（子项无权限等）：跳过该子树，记入 `result.errors`，继续，退出码 **1**。

### 2.3 stdin 批处理

v0.2 **不支持** `-` 从 stdin 逐行读入路径。参数 `-` 按字面路径处理（通常不存在 → 退出码 4）。见 §6。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行。夹具由 `samples/generate.ps1` 幂等生成。契约是命令行、输出结构与退出码——`samples/fixtures/tree` 当前没有零字节文件或空目录，故列出结果为空仍算成功。

示例 1 — 扫描仓库夹具树（无空项）：

```bash
emptyx samples/fixtures/tree
# → stdout: (空)
# → 退出码: 0
```

示例 2 — JSON 机器轨：

```bash
emptyx --json samples/fixtures/tree
# → stdout: 单个 JSON envelope，ok=true，result.items 为 []
# → 退出码: 0
```

示例 3 — 只列零字节文件：

```bash
emptyx --kind file samples/fixtures/tree
# → stdout: (空)
# → 退出码: 0
```

发现空项与未发现空项**均为退出码 0**。零字节文件 / 空目录 / 「目录含空文件不算空目录」/ `--kind dir` / 逗号与重复 `--kind` / 非法 token 等分类用例用 `t.TempDir()` 覆盖，不写入 `--help`。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

**listing 语义（写死）**：emptyx 是列出扫描结果的工具，不是「找到空项=失败」或「没有空项=否」的检查器。

- **扫描成功（含 0 条空项）→ 0**。`ok=true`，`items` 可为 `[]`。
- **不**用 1 表示「未发现空项」，也**不**用 1 表示「发现了空项」。`--kind` 把某一类滤掉后若 `items` 为空，仍为 **0**。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 全部顶层路径扫描完成且无深层跳过项（无论是否发现空项） |
| 1 | 一般性失败 / 部分失败 | 深层子项无权限或遍历出错：仍输出已发现项，JSON 把跳过项收进 `result.errors` |
| 2 | 用法错误 | 未知 flag、非法 `--kind`、`--kind` 缺值 |
| 3 | 输入无效 | 路径参数为空字符串或仅空白 |
| 4 | 资源不存在 | **顶层**指定路径不存在 |
| 5 | 权限不足 | **顶层**路径本身无权限访问 |
| 10–63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | 预留（v0.2 无超时控制，不会出现） |

信号处理：收到 SIGINT/SIGTERM 时停止遍历，退出 130 / 143（shell 惯例）。

v0.2 实际可能出现的退出码：**0、1、2、3、4、5、130、143**。退出码 124 预留不出现。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"emptyx"`。

成功（示意；真实路径随调用而变）：

```json
{
  "tool": "emptyx",
  "version": "0.2.0",
  "command": "emptyx",
  "ok": true,
  "result": {
    "roots": ["."],
    "empty_files": 1,
    "empty_dirs": 1,
    "items": [
      {"path": "empty", "kind": "dir"},
      {"path": "z.txt", "kind": "file"}
    ],
    "errors": []
  },
  "error": null
}
```

`samples/fixtures/tree` 无空项时 `items` 为 `[]`，`empty_files` / `empty_dirs` 为 0，`ok` 仍为 true。`--kind file` 时 `empty_dirs` 为 0 且 `items` 不含 `kind=dir`。本版 **不** 在 result 中新增 `kinds` 字段。

顶层不存在（`emptyx --json no-such-emptyx-path`）：

```json
{
  "tool": "emptyx",
  "version": "0.2.0",
  "command": "emptyx",
  "ok": false,
  "result": null,
  "error": {
    "code": "not_found",
    "message": "no-such-emptyx-path: 路径不存在"
  }
}
```

部分失败：`ok=false`，`result` 仍给出已发现项，`error.code="partial_failure"`。

用法 / 输入错误：`result` 为 `null`，`error.code` 为 `usage_error` / `invalid_input`。非法 `--kind` 为 `usage_error`。

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `EmptyReport`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `roots` | string[] | 非空 | 用户给出的顶层路径（缺省为 `["."]`） |
| `empty_files` | int | 非空 | `items` 中 `kind=file` 的条数（已按 `--kind` 过滤） |
| `empty_dirs` | int | 非空 | `items` 中 `kind=dir` 的条数（已按 `--kind` 过滤） |
| `items` | object[] | 非空数组（可空元素） | 空项列表；无空项或被 `--kind` 滤空时为 `[]` |
| `items[].path` | string | 非空 | 展示路径（保留用户给出的根前缀） |
| `items[].kind` | string | 非空 | `file` 或 `dir` |
| `errors` | object[] | 非空数组（可空元素） | 深层跳过项；无则 `[]` |
| `errors[].path` | string | 非空 | 出错路径 |
| `errors[].code` | string | 非空 | 见 §4.3 |
| `errors[].message` | string | 非空 | 人类可读说明 |

无 `bytes` 字段（体积归 sizex）。无 `lines` 字段（行统计归 linex）。无 `kinds` 字段（过滤只体现在 `items` 与计数）。

### 4.3 错误码（error.code）

`not_found` · `permission_denied` · `partial_failure` · `io_error` · `usage_error` · `invalid_input`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `not_found` | 4 | 顶层路径不存在 |
| `permission_denied` | 5 | 顶层路径无权限（深层同码但计入 `result.errors`，总退出码 1） |
| `partial_failure` | 1 | 深层至少一项跳过；envelope 顶层 `error` |
| `io_error` | 1 | 深层其它 I/O 错误（计入 `result.errors`） |
| `usage_error` | 2 | 未知 flag / 非法 `--kind` / `--kind` 缺值 |
| `invalid_input` | 3 | 空路径字符串 / 仅空白 |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 每行 `kind<TAB>path`（`file` / `dir`）；无空项则空；`-q` 时每行仅 path | `-v`/`-vv` 遍历摘要；用法/输入错误 |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |

颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。人类轨 stdout 不用颜色（管道友好）。

人类轨默认形态（示意；列为 TAB）：

```
dir	empty
file	z.txt
```

`--kind file` 时只输出 `file` 行。排序：展示路径 Ordinal 升序（先按 path，path 相同时 `dir` 先于 `file` 不会出现——同一路径只会有一种 kind）。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 路径参数在 Windows 上同时接受 `/` 与 `\`。
- 本工具不读文件内容，故无 CRLF/LF 文本语义；命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：Windows `/` 与 `\`、UTF-8 文件名（中文路径）、零字节 vs 非零字节、空目录 vs 「只含空文件的目录」、`--kind file` / `--kind dir`。
- 遍历是 I/O：单测用 `t.TempDir()` 实建树。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 `--remove` / 删除 / 移动（即便带 `--dry-run` 也不做；本版明确不做）。
- ❌ 不做 deep-empty（目录只含空文件或只含空子树也当空）。
- ❌ 不做按内容判断「空白文件」（不读文本；那会碰到 linex 的空行语义）。
- ❌ 不做体积统计、人类可读单位、`--disk-usage`（那是 sizex）。
- ❌ 不做行数 / 最长行 / `--extensions`（那是 linex）。
- ❌ 不做 `--max-depth`、`--exclude`、`-L/--follow`（v0.3+）。
- ❌ 不做 stdin 路径批处理、配置文件、man 页、shell 补全（v0.2 仅 `--help`）。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数、`--kind` StringArray） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx / waitx / portcheck / dnsx / driftx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `os` / `io/fs` / `path/filepath` | 只读遍历、`Lstat` / `ReadDir` | 标准库 | doublestar 等 | v0.2 无 glob 排除，标准库足够 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 dnsx / portcheck | N/A |
| `context` | 中断取消 | 标准库 | — | SIGINT/SIGTERM 停遍历 | N/A |

不引入 Cobra。不把 sizex 的 `internal/core` walk 或 driftx 的 `--scope` 解析抽成共享库。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.2 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 改 | 追加 `--kind` 用例；`--version` 期望改为 `0.2.0` |
| `.github/workflows/release-go.yml` | 不改 | `emptyx-v*` 已覆盖 |
| `README.md` | 改 | 工具状态表 emptyx 行升到 v0.2.0 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | `--help` 示例仍用已有 `tree` 夹具 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/emptyx` |

不改 sizex / linex / dnsx / waitx / retryx / portcheck 行为与 golden。

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。复用 `release-go.yml`（`emptyx-v*` 已接入，本版不改 workflow）。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/emptyx.exe ./cmd/emptyx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/emptyx     ./cmd/emptyx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/emptyx     ./cmd/emptyx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `emptyx.exe` |
| `linux-x64` / `osx-arm64` | `emptyx` |

- 版本 `0.2.0`，独立附注标签 `emptyx-v0.2.0`。
- `-V/--version` 输出 `emptyx 0.2.0`。
- 项目位置：`xutils-go/cmd/emptyx/` + `xutils-go/internal/emptyx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 dnsx：`cli` 装配 pflag / 颜色 / 调度；`core` 做 `Lstat`/`ReadDir` 遍历并产出 `EmptyReport`；`output` 只渲染该 report。
- `--kind` 解析为纯函数（`ParseKindTokens`）并单测；遍历仍是 I/O：用 `t.TempDir()` 覆盖零字节文件、非空文件、空目录、含空文件的目录、`--kind file` / `--kind dir`、缺路径=4、Windows `/` 与 `\`。
- 命令级：进程内 `cli.Run`；人类轨与 `--json` 双覆盖。
- `--help` 三条示例均有对应测试（夹具缺失则 Skip 并提示 `pwsh samples/generate.ps1`）。逗号分隔、重复 `--kind`、非法 token 用单测覆盖。
- 不把遍历写成无 I/O 的假纯函数。

本版只交付 §2.0「v0.2」行：`--kind file|dir`。`--remove`、`--max-depth`、`--exclude`、`-L` 不得以「顺便」名义进入本版。
