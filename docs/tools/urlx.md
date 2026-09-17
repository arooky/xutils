# urlx — URL/URI 分解器

> 状态：v0.1 已发布 · 技术栈：Go · 版本目标：0.1.0
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线 · 日期：2026-09-17
> urlx 是 Go 项目（`xutils-go/`）的第九个工具。落地路径：`cmd/urlx` + `internal/urlx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。早期方案中的 `urlx parse` 降为平坦入口（conventions §1.1：单一核心动作）。

## 1. 一句话定位

urlx 分解用户给出的**一条** URL/URI 为 scheme / host / port / path / query / fragment；**不是 curl**，默认不触碰网络与文件系统。

核心边界（防止功能膨胀）：

- 只做「把这一条字面量拆成 URI 分量」，不发 HTTP、不读盘、不改查询串。
- v0.1 只 parse；规范化仅作为同源字段 `normalized`（标准库 `(*url.URL).String()` 重建），不做 encode/decode 全家桶、不做 `--set` query。
- 输入必须由用户显式给出；不做 stdin 批处理、不做相对 URL 相对某个 base 的 join。
- 解析是纯函数；与网络 / 文件系统无关。

### 1.1 与 pathx / dnsx 的分界

| | urlx | pathx | dnsx |
|--|------|-------|------|
| 动作 | 拆一条 URI 的分量 | 解释/转换文件系统路径 | 查一次系统 DNS |
| 输入 | URL/URI 字面量 | 路径字符串 | 主机名 |
| 读什么 | 无 I/O | 默认纯词法；`resolve` 例外 | 系统解析器（I/O） |
| `file:` | 仍当 URI 分量输出 | `pathx uri` 做路径 ↔ file URI | 不处理 |

脚本里「这条 URL 的 host/query 是什么」用 urlx；「这个文件系统路径怎么写」用 pathx；「这个名字现在解析成什么 IP」用 dnsx。

### 1.2 对标与取舍

| 工具 | 核心能力 | urlx 采纳 | urlx 不采纳 |
|------|----------|-----------|-------------|
| `net/url.Parse` | RFC 3986 词法拆分 | 解析 oracle、`String()` 重建 | `ParseQuery` / `QueryUnescape`（丢顺序、`+` 当空格） |
| 浏览器 URL API | href / 分量 | 分量 + `normalized` | 发请求、解析相对 base |
| curl | 请求 | 无 | HTTP 方法、header、重试 |
| 早期方案 `urlx parse` | 人类轨分量块 | 平坦 `urlx <url>` + 分量输出 | 子命令 `parse`；encode/decode/join/query --set |

入口形态（conventions §1.1）：只有一个核心动作——「分解这一条 URI」，故 **平坦式**（无子命令）。`<url>` 是名词参数。

## 2. 命令面

```
urlx [选项] <url>
```

`command` 字段恒等于工具名 `urlx`（对齐 sizex / dnsx / exitx / recentx 平坦式惯例）。

| 位置参数 | 约束 |
|----------|------|
| 单参数 `<url>` | 非空 URI 字面量；UTF-8 |
| 缺省 / 多余 | 用法错误（退出码 **2**） |

单独 `-` **不当** stdin：按字面交给解析器（`net/url.Parse("-")` 成功则为相对路径，退出 **0**）。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| **v0.1（第一版）** | 分解一条 URI；分量 + `normalized`；JSON 机器轨 | 最小可用集 |
| v0.2+（仅记录不实现） | encode/decode、join、`--set` query、`--normalize` 旗标、stdin 批处理、IDNA | 见 §6 |

v0.2+ 扩展**不得**把 urlx 做成 curl 或 pathx。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `ParseReport` |
| `-q, --quiet` | 只输出结果本身：stdout 一行 `normalized`；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出解析摘要（input、scheme、host）；`-vv` 追加 query 项数 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.4） |
| `-V, --version` | 版本，输出 `urlx 0.1.0` |

**不提供 `--dry-run`**：urlx 默认不修改系统状态，解析是纯词法；`--dry-run` 无意义、不实现。

v0.1 **无工具专有选项**（无 `--normalize` / `--set`）。

### 2.2 解析规则

失败 → 退出码 **3**，`error.code=invalid_input`，**不**当用法错误：

- 先 `TrimSpace`。空 / 仅空白：若位置参数存在但 trim 后为空 → **3**。
- trim 后仍含未编码空白（`unicode.IsSpace`）→ **3**（比 `net/url.Parse` 更严：拒绝 `http://ex ample.com`）。
- 其余交给 `net/url.Parse`；其 error → **3**。
- 解析成功 → **0**，含无 scheme 的 URI-reference（如 `/api?x=1`）。

query 拆分（写死）：

- 使用 `URL.RawQuery`（不含 `?`）。
- 按 `&` 分段，再按**第一个** `=` 分成 key/value；无 `=` 则 value 为空字符串。
- 空段（连续 `&&` 或首尾 `&`）丢弃。
- key 与 value 各自 `url.PathUnescape`（只做百分号解码；失败则保留原文）。
- **不用** `url.ParseQuery` / `QueryUnescape`：保留重复键顺序；`+` **不当**空格。

其它分量：

- `host` = `URL.Hostname()`（不含端口；IPv6 无方括号）。
- `port` = `URL.Port()`（未写端口则为空字符串，不填默认 80/443）。
- `host_port` = `URL.Host`（可能含端口；IPv6 带方括号）。
- `user` / `password`：无 userinfo 时为空字符串。
- `opaque`：非层级 URI（如 `mailto:a@b`）走 opaque；层级 URI 为空。
- `normalized` = 解析后 `(*url.URL).String()`。不做额外 RFC 规则、不做 IDNA/punycode、不剥默认端口。
- 不发起网络、不读盘、不把 `file:` 转成 OS 路径。

### 2.3 stdin 批处理

v0.1 **不支持** `-` 从 stdin 逐行读入。见 §6。

### 2.4 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行，不依赖 samples 夹具。Windows / PowerShell 下含 `?` / `#` 的字面量必须加引号（示例已加）。契约是命令行、输出结构与退出码。

示例 1 — 分解含 user / 端口 / query / fragment 的 HTTPS URL：

```bash
urlx "https://user@example.com:8443/api?a=1#result"
# → stdout: scheme/user/host/port/path/query/fragment 分量块
# → 退出码: 0
```

示例 2 — JSON 机器轨：

```bash
urlx --json "https://example.com/search?q=xutils"
# → stdout: 单个 JSON envelope，ok=true，result.host=example.com
# → 退出码: 0
```

IPv6、相对 URI、空白拒绝、畸形 `http://[` 用单测覆盖，不写入 `--help`。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

urlx 是**解释器**，不是检查器：能拆开就是成功，与「这条 URL 现在能不能访问」无关。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | `net/url.Parse` 成功且无未编码空白 |
| 1 | 一般性失败 / 结果为否 | v0.1 **不占用** |
| 2 | 用法错误 | 未知 flag、缺参数、多余参数 |
| 3 | 输入无效 | 空字面量、含未编码空白、`net/url.Parse` 失败 |
| 4 | 资源不存在 | v0.1 **不占用**（不访问网络/文件系统） |
| 5 | 权限不足 | v0.1 **不占用** |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.1 无超时控制，不会出现） |

v0.1 实际可能出现的退出码：**0、2、3**。退出码 1 / 4 / 5 / 124 预留不出现。瞬时纯函数，不处理 SIGINT/SIGTERM 专属退出。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。平坦式：`command` 恒为 `"urlx"`。

成功（`urlx --json "https://user@example.com:8443/api?a=1#result"`）：

```json
{
  "tool": "urlx",
  "version": "0.1.0",
  "command": "urlx",
  "ok": true,
  "result": {
    "input": "https://user@example.com:8443/api?a=1#result",
    "scheme": "https",
    "user": "user",
    "password": "",
    "host": "example.com",
    "port": "8443",
    "host_port": "example.com:8443",
    "path": "/api",
    "opaque": "",
    "raw_query": "a=1",
    "query": [{"key": "a", "value": "1"}],
    "fragment": "result",
    "normalized": "https://user@example.com:8443/api?a=1#result"
  },
  "error": null
}
```

无法解析（`urlx --json "http://["`）：

```json
{
  "tool": "urlx",
  "version": "0.1.0",
  "command": "urlx",
  "ok": false,
  "result": null,
  "error": {
    "code": "invalid_input",
    "message": "http://[: 无法解析为 URL/URI"
  }
}
```

用法错误：`result` 为 `null`，`error.code` 为 `usage_error`。

### 4.2 result schema

人类轨与 `--json` 同源，均渲染同一 `ParseReport`。缺省分量为**空字符串**（`query` 为 `[]`），不用 null。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `input` | string | 非空 | trim 后的用户字面量 |
| `scheme` | string | 可空串 | 方案；相对 URI 为空 |
| `user` | string | 可空串 | userinfo 用户名 |
| `password` | string | 可空串 | userinfo 密码；未给出则为 `""` |
| `host` | string | 可空串 | `Hostname()`，不含端口 |
| `port` | string | 可空串 | 显式端口；未写则为 `""` |
| `host_port` | string | 可空串 | `URL.Host`（可能含端口 / IPv6 方括号） |
| `path` | string | 可空串 | 路径 |
| `opaque` | string | 可空串 | 非层级 URI 的 opaque 部分 |
| `raw_query` | string | 可空串 | 原始查询串（不含 `?`） |
| `query` | object[] | 非空数组（可空元素） | 保序 `{key,value}`；无查询为 `[]` |
| `query[].key` | string | 可空串 | 查询键 |
| `query[].value` | string | 可空串 | 查询值 |
| `fragment` | string | 可空串 | 片段（不含 `#`） |
| `normalized` | string | 非空 | `(*url.URL).String()` 重建 |

### 4.3 错误码（error.code）

`usage_error` · `invalid_input`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `usage_error` | 2 | 未知 flag / 缺参数 / 多余参数 |
| `invalid_input` | 3 | 空字面量、含未编码空白、或 `net/url.Parse` 失败 |

### 4.4 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 | 分量块（小写标签）；`-q` 时一行 `normalized` | `-v`/`-vv` 解析摘要；用法/输入错误 |
| `--json` | 单个 envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |

颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。人类轨 stdout 不用颜色（管道友好）。

人类轨默认形态（示意）：

```
scheme: https
user: user
host: example.com
port: 8443
path: /api
query:
  a = 1
fragment: result
```

scheme / host / port / path **始终**列出（空则值为空行右侧为空）。user / password / opaque / query / fragment 仅在非空时列出。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。
- 无文件系统路径参数；不把 `/` vs `\` 当路径分隔符解释。URI 字面量原样交给 `net/url`。
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：含 `?`/`#` 的引号字面量、IPv6 方括号 host、UTF-8 查询百分号解码、相对 URI、未编码空白拒绝。
- 解析是纯函数：单测不触碰网络与文件系统。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 encode / decode 全家桶（百分号编解码只用于拆开已有 query）。
- ❌ 不做 `urlx join`、相对 URL 相对某个 base 解析。
- ❌ 不做 `--set` / 修改 query（那是后续编辑器，不是分解器）。
- ❌ 不做 `--normalize` 旗标（v0.1 只把标准库 `String()` 放进 `normalized`；额外 RFC 规则 / 剥默认端口属 v0.2+）。
- ❌ 不做 HTTP 请求、TLS、重定向、cookie（那是 curl 的领域）。
- ❌ 不做 IDNA / punycode 转换。
- ❌ 不做把 `file:` URI 转成 OS 路径（那是 pathx `uri --decode` 的领域）。
- ❌ 不做 stdin 批处理、配置文件、man 页、shell 补全（v0.1 仅 `--help`）。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。
- ❌ 不改 pathx / dnsx 行为与 golden。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx / waitx / portcheck / dnsx / emptyx / exitx / recentx 同一解析器；Cobra 对平坦工具过重。**本阶段不改 go.mod**（无新 module） | N/A |
| `net/url` | URI 词法解析与 `String()` 重建 | 标准库 | 自写 RFC 3986 | 用户指定优先标准库 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 dnsx / exitx | N/A |

不引入 Cobra。不发网络请求。不把解析抽成跨工具共享库。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.1 | 说明 |
|------|------|------|
| `xutils-go/go.mod` | 不改 | 无新 module；复用已有 pflag |
| `scripts/smoke.ps1` | 改 | `-Tool` ValidateSet 增加 `urlx`；沿用 `Resolve-GoToolPath -Name urlx` |
| `.github/workflows/release-go.yml` | 改 | 标签白名单增加 `urlx-v*`；构建路径沿用 `./cmd/${TOOL}` |
| `README.md` | 改 | 工具状态表增加一行（目录登记，不改已发布工具行为） |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | 分解器无夹具依赖 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/urlx` |

不改 pathx / dnsx / sizex / exitx / recentx 行为与 golden。

## 8. 发布配置（Go 线）

C# Native AOT 模板不适用。发布形态：`CGO_ENABLED=0` 交叉编译静态单文件（conventions §7）。目标 `win-x64` / `linux-x64` / `osx-arm64`。复用 `release-go.yml`（改动范围见 §7.2）。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/urlx.exe ./cmd/urlx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/urlx     ./cmd/urlx
CGO_ENABLED=0 GOOS=darwin  GOARCH=arm64 go build -o dist/urlx     ./cmd/urlx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `urlx.exe` |
| `linux-x64` / `osx-arm64` | `urlx` |

- 版本 `0.1.0`，独立附注标签 `urlx-v0.1.0`。
- `-V/--version` 输出 `urlx 0.1.0`。
- 项目位置：`xutils-go/cmd/urlx/` + `xutils-go/internal/urlx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 exitx / dnsx：`cli` 装配 pflag / 颜色 / 调度；`core` 做解析并产出 `ParseReport`；`output` 只渲染该 report。
- 解析纯函数化并单测：完整 HTTPS 分量、query 保序与重复键、`+` 不当空格、相对 URI、IPv6、UTF-8 百分号、空白拒绝、畸形 `http://[`、`file:` 不转路径。
- 命令级：进程内 `cli.Run`；人类轨与 `--json` 双覆盖。
- `--help` 两条示例均有对应测试。
- 跨平台显式用例：含 `?`/`#` 的字面量、IPv6 方括号、UTF-8 查询、相对 URI、未编码空白。
