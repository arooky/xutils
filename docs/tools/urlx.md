# urlx — URL/URI 分解器

> 状态：v0.12.1 区分反斜杠与控制字符 · 技术栈：Go · 版本目标：0.12.1

## 现行契约

[解析网址](#22-解析规则)、[编解码](#23-encode--decode-规则)、[合并相对地址](#24-join-规则)和[修改分量](#25-set-规则)都在本地完成。静态补全用[独立选项](#211-静态补全)。

批量输入见[标准输入](#26-stdin-批处理)。解析成功的[JSON](#4-json-输出)隐藏密码，但路径和查询仍可能包含敏感值。§2.0 说明保留动作名和错误诊断的兼容变化。

## v0.12.1 区分反斜杠与控制字符

分解文本和诊断沿用 Go `strconv.QuoteRune` 的转义记法，同时把原文中的每个反斜杠显示为 `\\`。按输入扫描一次，避免再次转义已生成的序列。`%5Cn` 显示为 `\\n`，`%0A` 显示为 `\n`。验收同时覆盖查询键值、路径、片段、非法字节与控制字符，以及两种输入相邻的批处理。

只在写出可读字段时应用此规则。JSON 和 JSONL 按标准 JSON 编码，解析模型、密码遮蔽、`-q` 的完整地址和各项显式转换保持原样。分解字段含非法 UTF-8 时，JSON 可能以 U+FFFD 替换，核对字节应使用 `decode --json` 的 `output_hex`。

## v0.12.0 分解报告遮蔽密码

分解 `https://user:example@example.org/a%0Ab?x=A+&x=%1B` 时，原先的报告会将密码复制到三个字段，解码出的换行和 ESC 也会直接进入终端。参照 Go `net/url.URL.Redacted` 按 userinfo 边界处理密码，沿用已有诊断标记 `***`。保留用户名字面量、端口和查询顺序，不以全文替换干扰其他字段。未指定或空密码仍用空字符串表示。分解报告在序列化前同时遮蔽 `password`、`input` 和 `normalized`，JSONL 每一行规则相同。分解文本和诊断转义控制字符，JSON 解码后路径等字段仍含原始字符。

显式 `-q` 仍提供可用于后续请求的完整 URL。`--json` 和 `-q` 同用仍输出遮蔽后的分解报告。`join`、`set`、`--set`、`encode`、`decode` 是转换操作，保留其数据契约。调用方如需重建完整地址，改用仅带 `-q` 的转换，避免把结果写入日志。查询中的令牌、片段和嵌套 URL 不在密码遮蔽范围。

## v0.11.0 区分解码字节与可显示文本

`urlx decode %E6` 沿用 Go `net/url.PathUnescape`，得到一个字节 `e6`。Go `encoding/json` 会把无法解码为 UTF-8 的字节写成 U+FFFD，单看 `output` 无法与原本合法的 `%EF%BF%BD` 区分。保留文本输出原字节及原 JSON 字符串，解码成功时按[结果字段](#43-encode--decode-result-schema)提供 UTF-8 状态和必要的十六进制原文。编码结果和错误结构保持不变。

## v0.10.0 静态补全

为 Bash、Zsh 和 PowerShell 提供只读、离线、可直接加载的补全脚本。参照 Dnsx 的独立管理选项，以 `--completion` 避免把字面量 `completion` 变成保留动词。各动作、原有全局选项、URL、编码、IDNA、stdin、JSON 和错误契约保持不变。脚本只提供固定候选，不解析 URL，不查询历史或网络，不执行命令行内容。

## v0.9.5 日常使用

根帮助首例为 `urlx "https://user@example.com:8443/api?a=1#result"`。在本机拆分网址，不发起网络请求。未给出的分量可显示为空。未知选项、缺值和无效选项值在标准错误中用中文说明。保留原有机器错误消息、默认结果、退出码和参数语义。

## v0.9.4 依赖维护范围

沿用既有完整能力与 CLI、JSON 字段、退出码及默认行为。共享模块升级为 x/net v0.62.0、x/text v0.43.0、x/sys v0.49.0，本工具仅把实际链接的依赖计为运行依赖。

本工具 Windows/Linux 均实际链接 x/net/idna v0.62.0 与 x/text v0.43.0；x/sys 仅存在于共享模块图，不计为本工具运行依赖。
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> 负责人：xutils-go 线 · 日期：2026-11-22
> urlx 是 Go 项目（`xutils-go/`）的第九个工具。落地路径：`cmd/urlx` + `internal/urlx/{cli,core,output}`（避开 sizex 已占用的 `internal/{cli,core,output}`）。早期方案中的 `urlx parse` 在 v0.1 降为平坦入口；v0.2 把 encode/decode 升格为独立动词；v0.3 升格 join；v0.4 升格 set；v0.5 升格 IDNA；v0.6 升格 `--normalize`；v0.7 升格 ToUnicode 展示；v0.8 升格 stdin 批处理；**v0.9 升格可重复 `--set`**：默认 parse 入口可改 query，与动词 `set` 同一套覆盖逻辑。**v0.9.1 不新增 flag**：未改动的 query 段按原文保留；`--normalize` 剥端口时 IPv6（含 zone）保留方括号；诊断与 `-v` 遮蔽 userinfo 非空密码，多 URL 不再漏掉后一个。不改 `go.mod`。 **v0.9.2 修复 IDNA 适配边界**：映射注册名保留显式空端口；IPv6（含 Unicode / xn-- zone）不送入 IDNA。CLI / JSON 字段、退出语义与依赖保持。

## v0.9.3 输出失败契约修复

单次 parse / encode / decode / join / set 及 stdin 人读/JSONL 批处理在 stdout 写入失败时诊断到 stderr 并返回 1；批处理首错即停止，不继续写后续行。已写出的部分字节无法撤回，不在损坏的 stdout 上追加错误 envelope。帮助、版本、业务结果与成功路径的诊断输出均检查首个写入错误；短写且未返回 error 按 io.ErrShortWrite 处理，失败后不再向同一底层流写入。退出码优先级：已有业务非零码保持；仅原成功（0）转换为 I/O 失败（1）。正常数据内容与 JSON 字段保持不变。回归通过真实 CLI 注入立即失败与部分写入后失败的 writer，保留旧红新绿证据；不新增 flag 或依赖。 Unix 原生 fd1/fd2 的真实无读端管道可能在错误返回给 CLI 前由 Go 默认 SIGPIPE 终止；本次 Linux 实测为信号 13（父进程 returncode=-13，shell 常呈现 141），不把该平台信号终止冒写成显式返回 1。上述退出码优先级适用于能够返回到 CLI 的 I/O 错误。

## 1. 一句话定位

urlx 分解用户给出的 URL/URI 为 scheme / host / port / path / query / fragment，提供百分号编解码，能把相对引用接到 base，并能设置/覆盖 query 项后输出新 URL；非 ASCII 注册名按 IDNA 写成 A-label，JSON 另给 `host_unicode`（ToUnicode）；可选对重建 URL 做 `--normalize`；parse 可从 stdin 逐行批处理，也可在 parse 入口用可重复 `--set` 覆盖 query；**不是 curl**，默认不触碰网络与文件系统。

核心边界（防止功能膨胀）：

- 默认动作仍是「把这一条字面量拆成 URI 分量」，不发 HTTP、不读盘。
- v0.2 增加 `encode` / `decode`（百分号编解码）；v0.3 增加 `join`（标准库 `(*url.URL).ResolveReference`）；v0.4 增加动词 `set`（覆盖 query）；v0.5 在 parse / join / set 的 host 上做 IDNA（`golang.org/x/net/idna` Lookup，纯函数映射）。v0.6 增加 `--normalize`：只改写 parse 的 `normalized`、join 的 `resolved`、set 的 `href`；缺省仍是标准库 `(*url.URL).String()`。v0.7 增加 `host_unicode`（ToUnicode 展示）；不做 `--idna` 旗标。v0.8 增加 parse 的 stdin 批处理（单独 `-`）；encode / decode / join / set **不**把 `-` 当 stdin。v0.9 增加可重复 `--set <key>=<value>`：用在默认 parse 入口（含 stdin `-`），与动词 `set` 同一套 query 覆盖逻辑；encode / decode / join / 动词 `set` 传 `--set` → 退出码 **2**。
- 缺省仍须显式给出一条 `<url>`；单独 `-` 才读 stdin。解析、编解码、join 与 set 都是纯函数；**读 stdin 是 I/O**，不得当成纯函数。IDNA（ToASCII / ToUnicode）与 `--normalize` 不查网、不读盘。

### 1.1 与 pathx / dnsx 的分界

| | urlx | pathx | dnsx |
|--|------|-------|------|
| 动作 | 拆一条 URI 的分量；百分号编解码；相对引用接到 base；覆盖 query | 解释/转换文件系统路径 | 查一次系统 DNS |
| 输入 | URL/URI 字面量、待编解码字符串，或 parse 的 stdin 逐行 URL | 路径字符串 | 主机名 |
| 读什么 | 缺省无 I/O；parse `-` 读 stdin | 默认纯词法；`resolve` 例外 | 系统解析器（I/O） |
| `file:` | 仍当 URI 分量输出 | `pathx uri` 做路径 ↔ file URI | 不处理 |

脚本里「这条 URL 的 host/query 是什么（含 Unicode 域名的 A-label 与 `host_unicode`）」「这段字面量怎么百分号编解码」「相对路径接到这个 base 是什么」或「把 query 某键改成新值后的 URL 是什么」用 urlx；「这个文件系统路径怎么写」用 pathx；「这个名字现在解析成什么 IP」用 dnsx（dnsx 仍接收主机名，不替 urlx 做 IDNA）。

### 1.2 对标与取舍

| 工具 | 核心能力 | urlx 采纳 | urlx 不采纳 |
|------|----------|-----------|-------------|
| `net/url.Parse` | RFC 3986 词法拆分 | 解析 oracle、`String()` 重建 | `ParseQuery` / `QueryUnescape`（丢顺序、`+` 当空格） |
| `net/url.PathEscape` / `PathUnescape` | 百分号编解码 | encode/decode；set 重建 query | `QueryEscape`（空格编成 `+`） |
| `(*url.URL).ResolveReference` | RFC 3986 相对引用解析 | `urlx join <base> <ref>` | 自写解析器、发请求 |
| 浏览器 URL API | href / 分量；`searchParams.set`；host IDNA；剥默认端口 | 分量 + `normalized`；join 对齐 `new URL(ref, base)`；set 对齐单值覆盖；host 转 A-label；`--normalize` 剥 http:80 / https:443 | 发请求、`append` 变数组、缺省即剥端口 |
| `golang.org/x/net/idna` | UTS #46 / IDNA2008 Lookup → A-label / ToUnicode | parse / join / set 的注册名 host；`host_unicode` | 注册（Registration）更严配置、查 DNS |
| curl | 请求 | 无 | HTTP 方法、header、重试 |
| 早期方案 `urlx parse` | 人类轨分量块 | 平坦 `urlx <url>` + 分量输出；v0.2 升格 encode/decode；v0.3 升格 join；v0.4 升格动词 `set`；v0.6 升格 `--normalize`；v0.7 升格 ToUnicode；v0.8 升格 parse stdin `-`；v0.9 升格 parse 入口可重复 `--set` | 子命令 `parse`；curl 式发请求 |

入口形态（conventions §1.1）：parse 仍是默认核心动作，故 **平坦** `urlx <url>`。encode / decode / join / set 是独立动词，占用首个位置参数。`<url>` / `<s>` / `<base>` / `<ref>` / `<key>=<value>` 是名词参数。可重复 `--set` 是修饰 parse 的选项，不是新动词；动词 `set` 与位置 `key=value` 保持不变。

## 2. 命令面

```
urlx [选项] <url>
urlx [选项] -
urlx encode <s>
urlx decode <s>
urlx join <base> <ref>
urlx set <url> <key>=<value>...
urlx --completion bash|zsh|pwsh
```

调度：pflag 吃掉全局 flag（含可重复 `--set`）后，**第一个位置参数**精确匹配 `encode` / `decode` / `join` / `set`（大小写敏感）则走对应动作，否则整段仍当 v0.1 `<url>` 解析。parse 入口若带 `--set`，按 §2.5.1 走同一套 set 覆盖，输出 `href` / SetReport（`command` 为 `"set"`）。

JSON `command` 字段：

| 动作 | `command` |
|------|-----------|
| 平坦 parse（无 `--set`） | `"urlx"`（对齐 sizex / dnsx / exitx / recentx 平坦式惯例） |
| encode | `"encode"` |
| decode | `"decode"` |
| join | `"join"` |
| set（动词，或 parse 入口带 `--set`） | `"set"` |

| 位置参数 | 约束 |
|----------|------|
| parse：单参数 `<url>` 或单独 `-` | 非空 URI 字面量，或恰好一个 `-` 表示 stdin（§2.6）；UTF-8 |
| encode/decode：动词 + 单参数 `<s>` | 待编解码字符串；UTF-8；**不** TrimSpace |
| join：动词 + `<base>` + `<ref>` | 两个 URI 字面量；UTF-8；各自 TrimSpace（与 parse 同源） |
| set：动词 + `<url>` + 一个或多个 `<key>=<value>` | `<url>` 与 parse 同源 TrimSpace；每个后续 token 必须含 `=` 且 key 非空 |
| 缺省 / 多余 | 用法错误（退出码 **2**） |

单独 `-` **仅 parse 表示 stdin**（§2.6）。encode / decode / join / set 收到 `-` 时按**字面量**处理（encode/decode 编解码字符串 `"-"`；join 当作 base 或 ref；set 当作 `<url>`），不读 stdin。core 层 `Parse("-")` 仍把 `-` 当相对路径；CLI 在 parse 且位置参数恰好为 `-` 时拦截为 stdin，不再把该 argv 交给解析器。

`-` 与其它位置参数混用（`urlx - extra`、`urlx extra -`、`urlx - -`）→ 退出码 **2**，未读 stdin。

### 2.0 版本分期

<details>
<summary>展开历次版本的能力与兼容差异</summary>

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.10 | 独立 `--completion bash\|zsh\|pwsh` | 输出静态脚本，保留原有动作和业务解析 |
| v0.1（已发布） | 分解一条 URI；分量 + `normalized`；JSON 机器轨 | 最小可用集 |
| v0.2（已发布） | `urlx encode <s>` / `urlx decode <s>` 百分号编解码；parse 保持兼容 | `urlx-v0.2.0` |
| v0.3（已发布） | `urlx join <base> <ref>`：标准库 `ResolveReference`；输出解析后的 URI | `urlx-v0.3.0`（本版不覆盖） |
| v0.4（已发布） | `urlx set <url> <key>=<value>...`：解析后设置/覆盖 query，输出新 URL | `urlx-v0.4.0`（本版不覆盖） |
| v0.5（已发布） | parse / join / set 对 host 做 IDNA：非 ASCII 注册名 → A-label（punycode）；ASCII / 已是 punycode 保持原样；非法 IDNA → 退出码 **3** | `urlx-v0.5.0`（本版不覆盖） |
| v0.6（已发布） | `--normalize`：parse / join / set 对输出 `normalized` / `resolved` / `href` 做额外规范化（剥 http 默认端口 80、https 默认端口 443；scheme 小写；空 path 保持标准库 `String()`） | `urlx-v0.6.0`（本版不覆盖） |
| v0.7（已发布） | parse / join / set 增加 `host_unicode`（IDNA ToUnicode）；人类轨 Host 行在 A-label 旁展示 Unicode | `urlx-v0.7.0`（本版不覆盖） |
| v0.8（已发布） | parse 单独 `-` 从 stdin 逐行读 URL 字面量（UTF-8，空行跳过）；`--json` 每行一个完整 envelope（JSONL，不包数组）；人类轨每条与单次 parse 相同的分量块，`-q` 仍一行 `normalized`；某行非法则该行失败，最终退出码取各行最大值；encode/decode/join/set 不支持 stdin（`-` 当字面量） | `urlx-v0.8.0`（本版不覆盖） |
| v0.9（已发布） | 可重复 `--set <key>=<value>` 用在默认 parse 入口：`urlx <url> --set a=1 --set b=2` 等价于 `urlx set <url> a=1 b=2`（同一套 query 覆盖，人类轨一行 `href`，`--json` 为 SetReport 且 `command=set`）；stdin `-` 与 `--set` 同现时对每行 URL 做 set，JSONL 每行完整 envelope；encode / decode / join / 动词 `set` 传 `--set` → **2** | 已发布 `urlx-v0.9.0`（本版不覆盖） |
| **v0.9.1（已发布）** | 无新 flag。未改动 query 按原文保留；IPv6（含 zone）剥默认端口时保留方括号；诊断与 `-v` 遮蔽 userinfo 非空密码，同一段诊断里的后一个 URL 不再漏掉密码。成功结果的 `input` / `password` 仍是原文 | 不扩命令面；附注标签 `urlx-v0.9.1` |
| **v0.9.2（历史补丁）** | IDNA 注册名写回保留端口后缀（含显式空端口）；以标准库 net/netip 识别 IPv6 zone，ToASCII / ToUnicode 都跳过 IP 字面量 | 不扩命令面；附注标签 urlx-v0.9.2，旧标签不移动 |

</details>

v0.2 兼容说明：v0.1 把单独的字面量 `encode` / `decode` 当相对 URI 解析（退出 0）。v0.2 将其保留为动词，缺少 `<s>` 时退出 **2**。若要分解这两个字面量，写成非精确匹配的 token（如 `urlx ./encode`）。

v0.3 兼容说明：v0.2 把单独的字面量 `join` 当相对 URI 解析（退出 0）。v0.3 将其保留为动词，缺少 `<base>` / `<ref>` 或多余参数时退出 **2**。若要分解这个字面量，写成 `urlx ./join`。

v0.4 兼容说明：v0.3 把单独的字面量 `set` 当相对 URI 解析（退出 0）。v0.4 将其保留为动词，缺少 `<url>` / `<key>=<value>`、token 不含 `=` 或 key 为空时退出 **2**。若要分解这个字面量，写成 `urlx ./set`。

v0.5 兼容说明：ASCII host（含已是 `xn--` 的 A-label）与 IPv4 / IPv6 **原样保留**（含大小写），既有 v0.4 用例继续成立。仅当 host 含非 ASCII 时才调用 `idna.Lookup.ToASCII` 并写回 `host` / `host_port` / `normalized` / `resolved` / `href`。**不提供 `--idna` / `--no-idna`**：URL 分解器应对 Unicode 域名，且 conventions §1.2 禁止除 `--no-color` 外的 `--xxx`/`--no-xxx` 成对。encode / decode 不碰 host，行为不变。envelope `version` 升为 `0.5.0`。

v0.6 兼容说明：缺省不加 `--normalize` 时，`normalized` / `resolved` / `href` 仍是 IDNA 之后标准库 `(*url.URL).String()`（显式 `:80` / `:443` 保留），既有 v0.5 用例继续成立。加上 `--normalize` 才剥 http 默认端口 80 与 https 默认端口 443，并把 scheme 写成小写。空 path **不**擅自补 `/`（标准库 `String()` 对 `http://example.com` 不补）。**不**改已拆出的分量字段（`port` / `host_port` 仍反映原文显式端口）。encode / decode 忽略 `--normalize`（无重建 URL 可改）。envelope `version` 升为 `0.6.0`。

v0.7 兼容说明：`host` / `host_port` / `normalized` / `resolved` / `href` 仍是 A-label（或 ASCII 原文），既有 v0.6 用例的这些字段继续成立。JSON **始终**输出 `host_unicode`（无 omitempty）：空 host、IPv4、IPv6、不含 `xn--` 的 ASCII 时等于 `host`（含大小写，不调用 ToUnicode）；含 `xn--` 的 A-label 调用 `idna.Lookup.ToUnicode`，成功为 Unicode 串，失败或空串为 JSON `null` 且退出码仍 0。人类轨仅 parse 分量块的 Host 行在 A-label 旁展示 Unicode（写死 `host: <A-label> (<unicode>)`）；ASCII 相等时保持 `host: example.com`。join / set 的 `host_unicode` 取结果 URL 的 host。encode / decode 不碰 host。envelope `version` 升为 `0.7.0`。

v0.8 兼容说明：不传 `-` 时命令面、分量字段、人类轨、单次 `--json`（单个 indented envelope）与 v0.7 相同，envelope `version` 升为 `0.8.0`。encode / decode / join / set 的 `-` 仍是字面量。**破坏性**：v0.7 的 `urlx -` 把 `-` 当相对 URI 解析（退出 0）；v0.8 将其升格为 stdin。core `Parse("-")` 仍为相对路径。`--json -` 为 JSONL（每行完整 compact envelope），不是数组、也不是单次 parse 那种 indented 单对象。

v0.9 兼容说明：缺省不加 `--set` 时命令面、分量字段、人类轨、单次 `--json`、stdin 分量块 / JSONL（`command=urlx`）与 v0.8 相同，envelope `version` 升为 `0.9.0`。加上 `--set` 才走 set 覆盖：人类轨一行 `href`，`--json` 为 SetReport 且 `command=set`。`--set` 用 pflag `StringArray`（不按逗号拆）。动词 `set` 的位置 `key=value` 不变。

v0.9.1 兼容说明（不新增 flag，envelope `version` 升为 `0.9.1`）：命令面与 JSON 字段形状与 v0.9.0 相同。set 未改动的 query 段按原文保留；`--normalize` 剥端口时 IPv6（含 zone）保留方括号；诊断回显（人类轨错误与 `-v`）遮蔽 userinfo 非空密码，同一段诊断里的后一个 URL 不再漏掉密码。成功结果里的 `input` / `password` 仍是原文。不改 `go.mod`。

后续扩展**不得**把 urlx 做成 curl 或 pathx。

### 2.1 全局 flag（继承全局契约）

保留 flag 语义严格遵循 conventions §1.2，长 flag 一律 kebab-case，不改义。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4）；parse 同源 `ParseReport`，parse 带 `--set` 与动词 set 同源 `SetReport`，encode/decode 同源 `CodecReport`，join 同源 `JoinReport`。单次调用仍是**一个** indented envelope；stdin 批处理（`-`）为 **JSONL**：每行一个完整 envelope，禁止包成数组、禁止第二套字段 |
| `-q, --quiet` | 只输出结果本身：parse 时 stdout 一行含原密码的重建地址；parse `--set` / 动词 set 时一行 `href`；encode/decode 时一行 `output`；join 时一行 `resolved`（与默认人类轨相同）；**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 向 **stderr** 输出摘要：parse 为 input/scheme/host；encode/decode 为动作与 input/output 长度；join 为 base/ref；set 为 input 与覆盖键；`-vv` 在 parse 上追加 query 项数 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用 |
| `-h, --help` | 帮助，含 ≥2 条真实可运行示例（§2.7） |
| `-V, --version` | 版本，输出 `urlx 0.12.1` |
| `--completion <shell>` | 独立输出 Bash、Zsh 或 PowerShell 补全，见 §2.1.1 |
| `--normalize` | parse / join / set：对输出 `normalized` / `resolved` / `href` 做额外规范化（§2.2）；缺省关。encode / decode 忽略 |
| `--set <key>=<value>` | 可重复。仅默认 parse 入口（含 stdin `-`）：按 §2.5 覆盖 query，输出与动词 `set` 相同（一行 `href` / SetReport）。encode / decode / join / 动词 `set` 出现本旗标 → **2**。pflag `StringArray`，不按逗号拆 |

**不提供 `--dry-run`**：urlx 默认不修改系统状态，解析、编解码、join 与 set 是纯词法；`--dry-run` 无意义、不实现。

v0.9 **工具专有选项**：`--normalize`（缺省关）与可重复 `--set`（缺省不加则 parse 与 v0.8 相同）。无 `--idna` 旗标；IDNA ToASCII 与 ToUnicode 缺省开启。stdin 批处理走位置参数 `-`。动词 `set` 仍用位置 `key=value`，禁止与 `--set` 混用。

### 2.1.1 静态补全

- 仅允许单独一次 `--completion bash`、`--completion zsh` 或 `--completion pwsh`，也接受 `--completion=<shell>`。值大小写敏感。成功时仅输出 UTF-8、LF 结尾的脚本，返回 0。写失败沿用首错约定，返回 1。
- 缺值、未知值、重复、与任何选项（包括帮助、版本、JSON）、位置参数或尾随 `--` 混用，返回 2。stdout 为空，stderr 提示用法，不回显传入的字符串。正常业务命令的 `--` 边界后仍按字面量处理。生成脚本不读 stdin，不写用户配置。
- 首个位置可补 `encode`、`decode`、`join`、`set`，已用 `--set` 时只走默认入口。选项可置于动作之后。仅默认入口（含 `-`）推荐 `--set`，仅默认、join、set 推荐 `--normalize`，`--completion` 仅独立推荐。支持 shell 枚举和布尔选项的 `=true` / `=false` 补全。遇到 `--` 后停止补全。
- URL、路径、查询参数、编码文本、`--set` 的自由输入不提供候选。只对静态候选做前缀匹配，不执行目标程序、命令替换或 PowerShell 语法树，不复制用户输入到候选或诊断。Shell 自身的历史记录、输入显示和第三方插件不在工具控制范围。
- 验收在 Bash 中加载并调用已注册函数，Zsh 使用私有 PTY 实按 Tab，PowerShell 使用 `TabExpansion2`。检查动作、值、互斥、边界和含合成敏感内容的输入，设置执行哨兵。Linux 可用 `URLX_ZSH` 指定程序、`URLX_ZSH_PREFIX` 指定解包前缀；Windows 验证 Bash 和 PowerShell，Zsh 在 Linux 验收。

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

- `host` = `URL.Hostname()`（不含端口；IPv6 无方括号）。**IDNA ToASCII 之后**的值：非 ASCII 注册名为 A-label。
- `host_unicode` = 对 `host` 做 ToUnicode 的展示值（§2.2.2）。始终输出；ASCII 时等于 `host`；失败为 JSON `null`。
- `port` = `URL.Port()`（未写端口则为空字符串，不填默认 80/443）。
- `host_port` = `URL.Host`（可能含端口；IPv6 带方括号；注册名 host 为 IDNA 之后的 A-label）。
- `user` / `password`：无 userinfo 时为空字符串。
- `opaque`：非层级 URI（如 `mailto:a@b`）走 opaque；层级 URI 为空。
- `normalized` 由 IDNA 写回 host 后的 `(*url.URL).String()` 遮蔽非空密码得到。缺省**不**剥默认端口、**不**把重建串里的 A-label 转回 Unicode。若给了 `--normalize`，再对副本做 §2.2.1 写死规则后 `String()`；已拆出的 `scheme` / `host` / `port` / `host_port` / `path` 仍来自规范化之前的 URL。`host_unicode` 独立于 `normalized`。
- 不发起网络、不读盘、不把 `file:` 转成 OS 路径。

IDNA ToASCII（parse / join / set 共用 `parseLiteral`，缺省开启、无旗标）：

- `net/url.Parse` 成功后，对 `Hostname()` 做映射。空 host、IPv4、IPv6（`net/netip.ParseAddr` 能解析，含 zone）跳过。
- host **全部为 ASCII**（含已是 `xn--` 的 punycode）→ **不调用** ToASCII，原样保留（兼容既有用例与大小写）。
- 含非 ASCII 的注册名 → `idna.Lookup.ToASCII`（UTS #46 / IDNA2008 Lookup，浏览器查找配置）。成功则把 A-label 写回 `URL.Host`（只替换注册名，保留原端口后缀，含显式空端口 `:`；非 IP 故无方括号）。
- `ToASCII` 失败或得到空串 → 退出码 **3**，`error.code=invalid_input`。
- encode / decode 不是 URI 分解，不做 IDNA。
- 映射是纯函数：不查 DNS、不发 HTTP。

#### 2.2.2 `host_unicode`（ToUnicode）写死规则

parse / join / set 成功时 **始终**输出 `host_unicode`（JSON 无 omitempty）。join / set 取**结果 URL**（`resolved` / `href` 对应 `*url.URL`）的 `Hostname()`，不是 base / 原文。

1. 空 host、IPv4、IPv6（含 Unicode / `xn--` zone）、或不含 `xn--`（大小写不敏感）的 ASCII 注册名 → `host_unicode` **等于** `host`（含 `Example.COM` 大小写；**不**调用 ToUnicode，避免 Lookup 改大小写）。
2. 含 `xn--` 的 A-label → `idna.Lookup.ToUnicode`。成功则为 Unicode 串（`xn--fsqu00a.com` → `例子.com`）；失败或空串 → JSON `null`，**退出码仍 0**（与 ToASCII 失败退出 3 不同）。
3. 人类轨 **仅 parse 分量块** 改 Host 行：当 `host_unicode != null` 且与 `host` 不同时写死为 `host: xn--fsqu00a.com (例子.com)`；ASCII 相等、空 host、或 ToUnicode 失败为 null 时保持 `host: example.com`。join / set 人类轨仍是一行 URL，不另写 Host 行。
4. **不**把 `normalized` / `resolved` / `href` 改成 Unicode；重建串仍是 A-label。

#### 2.2.1 `--normalize` 写死规则

缺省关。仅当用户给出 `--normalize` 时，对 **parse 的 `normalized`、join 的 `resolved`、set 的 `href`** 在 `String()` 前对 `*url.URL` **副本**应用下列规则（未知/冲突规则不加）：

1. **scheme 小写**：`u.Scheme = strings.ToLower(u.Scheme)`（`net/url.Parse` 已如此，本规则幂等）。
2. **剥默认端口**：scheme 为 `http` 且 `Port()=="80"`，或 scheme 为 `https` 且 `Port()=="443"` → 从 `Host` 去掉端口。IPv6 字面量（含 `fe80::1%eth0` 这类 zone）**保留方括号**，不把 zone 解进无括号 host。其它 scheme、非默认端口（含 `http:443` / `https:80` / `http:8080`）一律不剥。
3. **空 path 保持标准库**：不擅自补 `/`。`http://example.com` 的 `String()` 不带尾斜杠则输出也不带。

不折叠 path 的 `.`/`..`、不重排 query、不改 userinfo、不做 ToUnicode。encode / decode 忽略本旗标。

### 2.3 encode / decode 规则

`urlx encode <s>` / `urlx decode <s>` 对**整段** `<s>` 做百分号编解码，不是 URI 分解，也不走 pathx 的 file URI 规则。

- encode：`url.PathEscape`。空格 → `%20`（不编成 `+`）；`/` → `%2F`；非 ASCII 先 UTF-8 再逐字节编码；十六进制大写。
- decode：`url.PathUnescape`。只解百分号；`+` **不当**空格。
- **不** TrimSpace 载荷（首尾空格是合法待编码字符）。仅空字符串 `""` → 退出 **3** `invalid_input`。
- decode 非法百分号（`%ZZ`、截断的 `%E` / `%`）或解码后含 NUL → **3** `invalid_input`。单独 `%E6` 是合法单字节（可能非 UTF-8），按 `PathUnescape` 接受。
- 已编码串再 encode 会二次编码（`%` → `%25`），不做 normalize。
- 缺少 `<s>` 或多余参数 → **2** `usage_error`。
- 成功 → **0**；人类轨 stdout 一行 `output`。

**不用** `url.QueryEscape` / `QueryUnescape`，与 §2.2 query 拆分同源。

### 2.4 join 规则

`urlx join <base> <ref>` 把相对引用接到 base，**不是** HTTP 请求，也不是 pathx 的文件系统路径拼接。

- 对 `<base>` 与 `<ref>` 各自按 §2.2 词法规则解析（TrimSpace、拒绝未编码空白、`net/url.Parse`）。任一方失败 → **3** `invalid_input`；错误消息标明 `base` 或 `ref`。
- 两边都解析成功后，调用 `baseURL.ResolveReference(refURL)`（RFC 3986 §5.2）。`ref` 若已是绝对 URI，结果为 `ref` 的副本（忽略 base）。
- `resolved` = 两边按 §2.2（含 IDNA ToASCII）解析后 `ResolveReference` 再 `(*url.URL).String()`。给了 `--normalize` 则再套 §2.2.1。`host_unicode` 取结果 URL 的 host（§2.2.2）。不额外要求 base 必须带 scheme：若 base 本身是相对引用，结果也可能仍是相对 URI（标准库行为）。不发 HTTP。base 或 ref 的非法 IDNA 与非法 URI 一样 → **3**。
- 缺少 `<base>` 或 `<ref>`，或多余参数 → **2** `usage_error`。
- 成功 → **0**；人类轨 stdout 一行 `resolved`（`-q` 相同）。

解析是纯函数：单测不触碰网络与文件系统。

### 2.5 set 规则

`urlx set <url> <key>=<value>...` 解析一条 URI 后设置/覆盖 query 项，输出新 URL。**不是** HTTP 请求。动词 `set` 仍用位置 `key=value`；parse 入口的可重复 `--set` 见 §2.5.1。

- `<url>` 按 §2.2 词法规则解析。失败 → **3** `invalid_input`。
- 每个 `<key>=<value>` 按**第一个** `=` 切开。缺少 `<url>`、缺少任一 pair、某 token 不含 `=`、或 key 为空 → **2** `usage_error`。`a=`（空 value）合法；value **不** TrimSpace。
- **同 key 多次：后者覆盖**（写死；不做 append、不静默变数组）：
  - CLI 参数先按首次出现键序折叠：`a=1 b=2 a=3` 生效集为 `a=3, b=2`。JSON `set` 即此折叠后的 `{key,value}[]`。
  - 原 query 已有该 key：在**首次出现位置**改成新 value，并删掉后续同 key。
  - 原 query 没有该 key：追加到末尾。
- **未改动的段按原文保留**（顺序、`+`、无 `=` 的旗标、百分号大小写、`%2B` 与非法 `%zz`）。空段（`&&`）仍丢弃，不在保留之列。
- **被覆盖或新追加的段才重写**：赋值 token 的 key/value **不先解码**，再用 `url.PathEscape`（空格 → `%20`；`+` 保持为加号，不当空格）。PathEscape 不转义 `&` / `=`；重写时额外把裸 `&` 写成 `%26`，避免拆段。`=` 仍按第一个等号切分，不改用 `QueryEscape`（否则空格会变成 `+`）。已百分号编码的赋值会二次编码。
- 同 key：原段 key 用 `PathUnescape` 之后的文本，与赋值 token 的**字面** key 比较（因此 URL 里的 `%61` 与赋值 `a` 是同一 key；赋值 `%61` 不先解码，会变成另一条二次编码的 key）。
- 保留 fragment / path / userinfo / opaque。诊断回显另见 §4.7，不改这些结果字段。
- `href` = 改完 query 后 `(*url.URL).String()`（host 已经过 §2.2 IDNA ToASCII）。给了 `--normalize` 则再套 §2.2.1。`host_unicode` 取结果 URL 的 host（§2.2.2）。不发 HTTP。
- 成功 → **0**；人类轨 stdout 一行 `href`（`-q` 相同）。
- 动词 `set` 同时出现 `--set` → **2**（禁止两套赋值通道）；位置 `key=value` 保持为动词 set 的唯一赋值来源。

解析与覆盖是纯函数：单测不触碰网络与文件系统。

#### 2.5.1 parse 入口 `--set`

`urlx <url> --set a=1 --set b=2` **等价于** `urlx set <url> a=1 b=2`：调用同一套 `SetWith`（`collapseAssignments` + 后者覆盖）。不另写覆盖逻辑。`set` 数组 / `href` / `host_unicode` 都来自这次 `SetWith` 的 `*url.URL`。

- 人类轨 stdout **一行 `href`**（与动词 set 相同，不是 parse 分量块）。
- `--json` 为 **SetReport**，`command` 为 `"set"`（与动词 set 同一 envelope）。
- `--set` 可重复；pflag `StringArray`，**不**按逗号拆（value 可含 `,`）。
- `--set` 缺 `=`、key 为空、无 `<url>`、parse 多余位置参数 → **2**。非法 URI → **3**。
- `encode` / `decode` / `join` 带任何 `--set` → **2**（未执行该动词）。
- 缺省不加 `--set`：parse 仍分量块 / `command=urlx` / ParseReport，与 v0.8 兼容。

stdin `-` 与 `--set` 同现见 §2.6。

### 2.6 stdin 批处理

**仅 parse 支持。** 触发：pflag 吃掉全局 flag 后，位置参数**恰好**是单独一个 `-`（`urlx -`、`urlx --json -`、`urlx -q -`、`urlx --normalize -`、`urlx - --set a=1` 等）。缺省不传 `-` 时**不**读 stdin，与 v0.7 完全兼容。

**不支持的动词**：`encode` / `decode` / `join` / `set` 的 `-` 按字面量，不读 stdin（`urlx encode -` 编码字符串 `"-"`）。

**读入契约**（stdin 是 I/O，不得当纯函数；解析每条 URL 仍走 §2.2 纯函数；`--set` 覆盖走 §2.5 纯函数）：

- UTF-8；一行一条 URL 字面量。
- 空行与仅空白行跳过（不计入失败）。
- 首行剥 UTF-8 BOM（BOM 不计入 1 MiB）；行尾 `\r` 去掉（CRLF）。LF 与 CRLF 可混在同一次输入。最后一行没有换行也算一行。
- 读完再逐条处理（先缓冲全部行）。单行**内容**超过 1 MiB（字节，不含行尾）或读 stdin 失败 → 顶层致命：`error.code=io_error`，退出码 **1**，`--json` 时**单个** envelope（`result=null`），尚未开始逐行输出。
- 空 stdin（0 字节或仅空行）→ 无 stdout，退出码 **0**（不回退成用法错误）。

**输出契约**（禁止第二套字段）：

无 `--set`（与单次 parse 同源 `ParseReport`）：

- 人类轨默认：每条成功 URL 输出与单次 parse **相同的分量块**；多条之间空一行。某行非法 → 该行不写 stdout 块，错误写 stderr（`urlx: 错误：...`），继续后续行。
- `-q`：每条成功 URL 一行含原密码的重建地址（与单次 parse `-q` 相同）；失败行不写 stdout。
- `--json`：**JSONL**，每行一个完整 envelope（compact，无 indent），`command` 仍为 `"urlx"`，`result` 仍是同一 `ParseReport`（或失败时 `null`）。禁止包成数组、禁止裸 result、禁止汇总 envelope。`--json` 隐含 quiet。
- `--normalize` 对每一行生效，规则同 §2.2.1。

有 `--set`（与单次 `urlx <url> --set ...` / 动词 set 同源 `SetReport`）：

- 对每行 URL 做 set（同一套 `SetWith`）。
- 人类轨默认：每条成功 URL 一行 `href`（与动词 set 相同）；失败行不写 stdout，错误写 stderr，继续后续行。
- `--json`：**JSONL**，每行一个完整 envelope（compact），`command` 为 `"set"`，`result` 为同一 `SetReport`（或失败时 `null`）。禁止包成数组、禁止第二套字段。
- `--set` 本身非法（缺 `=`、key 为空）→ 顶层 **2**，未读 stdin。

**退出码**：各行退出码的**最大值**（成功 0、非法 URI / 非法 IDNA 3）。顶层用法错误（混用、`--set` 非法）为 2，未读 stdin。I/O 失败为 1。

**混用 → 退出码 2**：`-` 与任何其他位置参数同时出现（`urlx - extra`、`urlx extra -`、`urlx - -`）→ `usage_error`，未读 stdin、未解析。encode/decode/join/set 即使出现 `-` 也不走本节（字面量）。

### 2.7 示例即契约（`--help` 内嵌，每条都有对应测试）

以下示例真实可运行，不依赖 samples 夹具。Windows / PowerShell 下含 `?` / `#` 的字面量必须加引号（示例已加）。契约是命令行、输出结构与退出码。

示例 1 — 分解含 user / 端口 / query / fragment 的 HTTPS URL：

```bash
urlx "https://user@example.com:8443/api?a=1#result"
# → stdout: scheme/user/host/port/path/query/fragment 分量块
# → 退出码: 0
```

示例 2 — JSON 机器轨（parse）：

```bash
urlx --json "https://example.com/search?q=xutils"
# → stdout: 单个 JSON envelope，ok=true，command=urlx
#           result.host=example.com，result.host_unicode=example.com
# → 退出码: 0
```

示例 3 — 百分号编码：

```bash
urlx encode "中文 文件.txt"
# → stdout: %E4%B8%AD%E6%96%87%20%E6%96%87%E4%BB%B6.txt
# → 退出码: 0
```

示例 4 — 相对路径接到 base：

```bash
urlx join "https://example.com/api/" "../users"
# → stdout: https://example.com/users
# → 退出码: 0
```

示例 5 — 覆盖 query：

```bash
urlx set "https://example.com/search?q=old" "q=xutils"
# → stdout: https://example.com/search?q=xutils
# → 退出码: 0
```

示例 6 — 中文域名转 A-label（IDNA）：

```bash
urlx --json "https://例子.com/"
# → stdout: 单个 JSON envelope，ok=true，result.host=xn--fsqu00a.com
#           result.host_unicode=例子.com
#           result.normalized=https://xn--fsqu00a.com/
# → 退出码: 0
```

示例 7 — 剥 https 默认端口 443（`--normalize`；`-q` 输出 `normalized`）：

```bash
urlx --normalize -q "https://example.com:443/a"
# → stdout: https://example.com/a
# → 退出码: 0
```

示例 8 — A-label 输入的 ToUnicode 展示（人类轨 Host 行）：

```bash
urlx "https://xn--fsqu00a.com/"
# → stdout: host: xn--fsqu00a.com (例子.com)
# → 退出码: 0
```

示例 9 — stdin 批处理（parse 单独 `-`；一行一条）：

```bash
printf 'https://example.com/\nhttps://example.org/\n' | urlx -
# → stdout: 两条与单次 parse 相同的分量块（块间空一行）
# → 退出码: 0
```

示例 10 — stdin `--json` 为 JSONL（每行一个完整 envelope）：

```bash
printf 'https://example.com/\nhttps://example.org/\n' | urlx --json -
# → stdout: JSONL，两行完整 envelope，ok=true，command=urlx
#           禁止数组包装；字段与单次 parse 相同
# → 退出码: 0
```

示例 11 — parse 入口 `--set` 覆盖 query（与动词 set 的 href 相同）：

```bash
urlx "https://example.com/search?q=old" --set q=xutils
# → stdout: https://example.com/search?q=xutils
# → 退出码: 0
```

IPv6、相对 URI、空白拒绝、畸形 `http://[`、非法百分号 decode、join 非法 URI / 缺参数、set 缺 pair / 同 key 后者覆盖、ASCII host 原样、非法 IDNA、ToUnicode 失败为 null、http:80 剥端口、空 path 不补 `/`、非默认端口保留、stdin 空行跳过 / 某行非法取最大退出码 / `-` 混用退出 2 / encode `-` 当字面量 / encode 传 `--set` 退出 2 / stdin `--set` JSONL 用单测覆盖，不写入 `--help`。

示例 12 — 只打印 Bash 补全脚本，返回 0。

```sh
urlx --completion bash
```

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填触发场景，不改写 0–5 / 124 的含义。

urlx 是**解释器**，不是检查器：能拆开、能编解码、能 join 或能 set 就是成功，与「这条 URL 现在能不能访问」无关。`--normalize` 只改写重建字符串，不改变退出码。ToUnicode 失败只把 `host_unicode` 写成 `null`，不改变退出码。stdin 批处理时进程退出码取各行最大值；读 stdin 失败除外（见下表 1）。

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 生成静态补全脚本，或 parse：`net/url.Parse` 成功、无未编码空白、且 IDNA 成功（无 host / ASCII host 视为成功）；encode/decode：编解码成功；join：两边解析成功（含 IDNA）并完成 ResolveReference；set / parse `--set`：解析成功（含 IDNA）并完成覆盖；stdin 批处理：全部非空行成功，或 stdin 为空/仅空行 |
| 1 | 一般性失败 / 结果为否 | 可返回的写出失败，或读 stdin 失败或单行超过 1 MiB（`io_error`）。v0.7 及更早不占用 |
| 2 | 用法错误 | 补全参数无效或混用、未知 flag、缺参数、多余参数（含 `encode`/`decode` 缺少 `<s>`，`join` 缺少 `<base>`/`<ref>`，`set` 缺少 `<url>` / `<key>=<value>`、token 不含 `=` 或 key 为空）；**parse 的 `-` 与位置参数混用**；`--set` 缺 `=` / key 为空；encode / decode / join / 动词 `set` 传 `--set` |
| 3 | 输入无效 | parse：空字面量、含未编码空白、`net/url.Parse` 失败、或非法 IDNA ToASCII；encode/decode：空字符串、非法百分号、解码含 NUL；join：base 或 ref 非法 URI / 非法 IDNA；set / parse `--set`：`<url>` 非法 URI / 非法 IDNA；stdin 某行非法时该行计 3，进程取各行最大 |
| 4 | 资源不存在 | v0.9 **不占用**（不访问网络/文件系统；stdin 读失败走 1 而非 4） |
| 5 | 权限不足 | v0.9 **不占用** |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（v0.9 无超时控制，不会出现） |

v0.9 实际可能出现的退出码：**0、1、2、3**。退出码 4 / 5 / 124 预留不出现。瞬时纯函数（解析）不处理 SIGINT/SIGTERM 专属退出；读 stdin 是 I/O。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。parse 的 `command` 为 `"urlx"`；encode/decode/join/set 分别为 `"encode"` / `"decode"` / `"join"` / `"set"`。parse 入口带 `--set` 时 `command` 为 `"set"`（与动词 set 同一 SetReport）。`version` 为 `"0.12.1"`。单次调用（非 stdin `-`）仍输出**一个** indented envelope。stdin 批处理见 §4.8。

成功 parse（`urlx --json "https://user@example.com:8443/api?a=1#result"`）：

```json
{
  "tool": "urlx",
  "version": "0.12.1",
  "command": "urlx",
  "ok": true,
  "result": {
    "input": "https://user@example.com:8443/api?a=1#result",
    "scheme": "https",
    "user": "user",
    "password": "",
    "host": "example.com",
    "host_unicode": "example.com",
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
  "version": "0.12.1",
  "command": "urlx",
  "ok": false,
  "result": null,
  "error": {
    "code": "invalid_input",
    "message": "http://[: 无法解析为 URL/URI"
  }
}
```

成功 encode（`urlx encode --json "中文 文件.txt"`）：

```json
{
  "tool": "urlx",
  "version": "0.12.1",
  "command": "encode",
  "ok": true,
  "result": {
    "input": "中文 文件.txt",
    "output": "%E4%B8%AD%E6%96%87%20%E6%96%87%E4%BB%B6.txt"
  },
  "error": null
}
```

成功 join（`urlx join --json "https://example.com/api/" "../users"`）：

```json
{
  "tool": "urlx",
  "version": "0.12.1",
  "command": "join",
  "ok": true,
  "result": {
    "base": "https://example.com/api/",
    "ref": "../users",
    "resolved": "https://example.com/users",
    "host_unicode": "example.com"
  },
  "error": null
}
```

成功 set（`urlx set --json "https://example.com/search?q=old" "q=xutils"`）：

```json
{
  "tool": "urlx",
  "version": "0.12.1",
  "command": "set",
  "ok": true,
  "result": {
    "input": "https://example.com/search?q=old",
    "set": [{"key": "q", "value": "xutils"}],
    "href": "https://example.com/search?q=xutils",
    "host_unicode": "example.com"
  },
  "error": null
}
```

用法错误：`result` 为 `null`，`error.code` 为 `usage_error`。encode/decode/join/set 用法错误时 `command` 为对应动词；尚未识别动词时为 `"urlx"`。

### 4.2 parse result schema

人类轨与 `--json` 同源，均渲染同一 `ParseReport`。缺省分量为**空字符串**（`query` 为 `[]`），不用 null。`host_unicode` 例外：ToUnicode 失败时为 JSON `null`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `input` | string | 非空 | trim 后的用户字面量，非空密码已遮蔽 |
| `scheme` | string | 可空串 | 方案；相对 URI 为空 |
| `user` | string | 可空串 | userinfo 用户名 |
| `password` | string | 可空串 | 非空密码为 `***`，未给出或为空时是 `""` |
| `host` | string | 可空串 | `Hostname()`，不含端口；非 ASCII 注册名为 A-label |
| `host_unicode` | string \| null | 可空 | ToUnicode 展示（§2.2.2）；始终输出；ASCII 时等于 `host`；失败为 `null` |
| `port` | string | 可空串 | 显式端口；未写则为 `""` |
| `host_port` | string | 可空串 | `URL.Host`（可能含端口 / IPv6 方括号；注册名为 A-label） |
| `path` | string | 可空串 | 路径 |
| `opaque` | string | 可空串 | 非层级 URI 的 opaque 部分 |
| `raw_query` | string | 可空串 | 原始查询串（不含 `?`） |
| `query` | object[] | 非空数组（可空元素） | 保序 `{key,value}`；无查询为 `[]` |
| `query[].key` | string | 可空串 | 查询键 |
| `query[].value` | string | 可空串 | 查询值 |
| `fragment` | string | 可空串 | 片段（不含 `#`） |
| `normalized` | string | 非空 | IDNA 写回后重建，应用可选的 §2.2.1 规范化并遮蔽非空密码 |

### 4.3 encode / decode result schema

人类轨与 `--json` 同源，均渲染同一 `CodecReport`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `input` | string | 非空 | 用户给出的载荷（不 TrimSpace） |
| `output` | string | 非空 | 编码结果或解码后的显示文本。JSON 中无法表示的字节由 U+FFFD 替代 |
| `output_utf8` | boolean | 仅 decode 必有 | 原始解码字节是否为合法 UTF-8。为 true 时按 UTF-8 编码 `output` 即可恢复字节 |
| `output_hex` | string | 仅 `output_utf8=false` 时必有 | 整段解码结果的十六进制原文，每字节两位小写数字或字母，无前缀及分隔符 |

文本与 quiet 输出原始字节后再加换行。机器报告中的 `output_hex` 不包含额外换行。例如 `urlx --json decode 'A%FF%80'` 的结果是 `{"input":"A%FF%80","output":"A��","output_utf8":false,"output_hex":"41ff80"}`。结果可能含敏感数据，按原文保护。

### 4.4 join result schema

人类轨与 `--json` 同源，均渲染同一 `JoinReport`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `base` | string | 非空 | trim 后的 base 字面量 |
| `ref` | string | 非空 | trim 后的 ref 字面量 |
| `resolved` | string | 非空 | `ResolveReference` 后 `(*url.URL).String()`（host 已 IDNA ToASCII；`--normalize` 时再套 §2.2.1） |
| `host_unicode` | string \| null | 可空 | 结果 URL 的 ToUnicode（§2.2.2）；始终输出 |

### 4.5 set result schema

人类轨与 `--json` 同源，均渲染同一 `SetReport`。

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `input` | string | 非空 | trim 后的原 URL 字面量 |
| `set` | object[] | 非空数组 | 折叠后的覆盖项（首次出现键序） |
| `set[].key` | string | 非空 | 查询键 |
| `set[].value` | string | 可空串 | 查询值 |
| `href` | string | 非空 | 改完 query 后 `(*url.URL).String()`（host 已 IDNA ToASCII；`--normalize` 时再套 §2.2.1） |
| `host_unicode` | string \| null | 可空 | 结果 URL 的 ToUnicode（§2.2.2）；始终输出 |

### 4.6 错误码（error.code）

`usage_error` · `invalid_input` · `io_error`

| error.code | 退出码 | 触发场景 |
|------------|--------|----------|
| `usage_error` | 2 | 未知 flag / 缺参数 / 多余参数（含 set 缺 pair、token 不含 `=`、key 为空）；parse 的 `-` 与位置参数混用；`--set` 缺 `=` / key 为空；encode / decode / join / 动词 `set` 传 `--set` |
| `invalid_input` | 3 | parse：空字面量、含未编码空白、`net/url.Parse` 失败、或非法 IDNA；encode/decode：空字符串、非法百分号、解码含 NUL；join：base 或 ref 非法 URI / 非法 IDNA；set / parse `--set`：`<url>` 非法 URI / 非法 IDNA |
| `io_error` | 1 | 读 stdin 失败或单行超过 1 MiB（仅 parse `-`） |

### 4.7 双轨输出

| 模式 | stdout | stderr |
|------|--------|--------|
| 人类轨 parse | 分量块（小写标签），`-q` 时一行含原密码的重建地址 | `-v`/`-vv` 解析摘要；用法/输入错误 |
| 人类轨 parse stdin | 每条与单次 parse 相同的分量块，块间空一行；`-q` 每条一行 `normalized` | 失败行错误；`-v` 每条成功摘要 |
| 人类轨 parse `--set` | 一行 `href`（与动词 set 相同） | `-v` set 摘要；用法/输入错误 |
| 人类轨 parse stdin `--set` | 每条一行 `href` | 失败行错误；`-v` 每条成功摘要 |
| 人类轨 encode/decode | 一行 `output`（`-q` 相同） | `-v` 编解码摘要；用法/输入错误 |
| 人类轨 join | 一行 `resolved`（`-q` 相同） | `-v` join 摘要；用法/输入错误 |
| 人类轨 set | 一行 `href`（`-q` 相同） | `-v` set 摘要；用法/输入错误 |
| `--json`（单次） | 单个 indented envelope | 无进度（`--json` 隐含 quiet）；错误细节在 envelope 内 |
| `--json -`（stdin） | **JSONL**：每行一个完整 compact envelope；空 stdin 无输出；失败行 `ok=false`；带 `--set` 时 `command=set`、result 为 SetReport | 人类可读错误仍可写 stderr；机器细节在该行 envelope 内 |

颜色仅用于人类轨 stderr；不依赖颜色传达唯一信息。人类轨 stdout 不用颜色（管道友好）。

诊断回显（`error.message`、失败行 stderr、`-v` 摘要、用法错误里回显的参数）若含 userinfo 非空密码，换成 `***`。authority 从方案的 `://` 或协议相对 `//` 起算，查询串里更晚的 `://` 不是起点；空白不断开 userinfo（`https://u:secret value@h/` 仍遮蔽）。同一段诊断里的多个 URL 各自遮蔽：没有路径、查询或片段的前一个 URL 不吞掉后一个。无密码、空密码、以及文档中的 `http://[` 示例保持原文。成功分解的密码处理见 v0.12.0。

人类轨 parse 默认形态（示意）：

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

scheme / host / port / path **始终**列出（空则值为空行右侧为空）。user / password / opaque / query / fragment 仅在非空时列出。Host 行：当 `host_unicode` 非 null 且与 `host` 不同时写死为 `host: xn--fsqu00a.com (例子.com)`；ASCII 相等时保持 `host: example.com`。stdin 多条时重复该块，块与块之间空一行。

人类轨 encode 默认形态（示意）：

```
%E4%B8%AD%E6%96%87%20%E6%96%87%E4%BB%B6.txt
```

人类轨 join 默认形态（示意）：

```
https://example.com/users
```

人类轨 set 默认形态（示意）：

```
https://example.com/search?q=xutils
```

### 4.8 stdin JSONL

`urlx --json -` 每行一个完整 envelope（compact JSON，`SetEscapeHTML(false)`），与单次 parse **同一 schema**，禁止包成数组、禁止第二套字段、禁止结束时再写汇总行。`urlx --json - --set k=v` 每行完整 envelope 与单次 set **同一 schema**（`command=set`）。

成功行（示意，实际一行）：

```json
{"tool":"urlx","version":"0.12.1","command":"urlx","ok":true,"result":{"input":"https://example.com/","scheme":"https","user":"","password":"","host":"example.com","host_unicode":"example.com","port":"","host_port":"example.com","path":"/","opaque":"","raw_query":"","query":[],"fragment":"","normalized":"https://example.com/"},"error":null}
```

失败行（示意，实际一行）：

```json
{"tool":"urlx","version":"0.12.1","command":"urlx","ok":false,"result":null,"error":{"code":"invalid_input","message":"http://[: 无法解析为 URL/URI"}}
```

读 stdin 失败时**不是** JSONL 流：输出单个 indented envelope，`ok=false`，`error.code=io_error`。

## 5. 平台与编码规则

- 所有文本按 UTF-8 处理（conventions §4）。stdin 批处理的 URL 行同样是 UTF-8（§2.6）。
- 无文件系统路径参数；不把 `/` vs `\` 当路径分隔符解释。URI 字面量原样交给 `net/url`；encode/decode 原样交给 `PathEscape` / `PathUnescape`；join 原样交给 `Parse` + `ResolveReference`；set 原样交给 `Parse` + `PathEscape` 重建 query。
- 命令级输出使用 `\n`（Windows 控制台可能显示 CRLF，断言时允许 Trim）。
- 跨平台显式用例：含 `?`/`#` 的引号字面量、IPv6 方括号 host、UTF-8 查询百分号解码、相对 URI、未编码空白拒绝、UTF-8 百分号 encode（空格 → `%20`）、join 相对路径接到 HTTPS base、set 覆盖已有 query、parse `--set` 与动词 set 的 href 相同、中文域名 → A-label、`host_unicode` ToUnicode、ASCII host 原样、`--normalize` 剥 `:443`、stdin CRLF / 空行跳过。
- 解析、编解码、join 与 set 是纯函数：单测不触碰网络与文件系统（IDNA 为本地映射）。读 stdin 是 I/O：测试注入 `io.Reader`。交叉编译成功 ≠ 该平台运行验证通过。

## 6. 非目标

- ❌ 不做 append / 多值数组模式（同 key 写死为后者覆盖）。
- ❌ 不做 `--normalize` 以外的额外 RFC 规则（不折叠 path `.`/`..`、不重排 query、空 path 不补 `/`、不剥非 http/https 默认端口）。
- ❌ 不做 `--idna` / `--no-idna` 旗标（IDNA 缺省开启；ASCII 非 `xn--` 跳过 ToASCII / ToUnicode 以保持大小写兼容）。
- ❌ 不做把 `normalized` / `resolved` / `href` 改成 Unicode（重建串仍是 A-label；ToUnicode 只出现在 `host_unicode` 与 parse 人类轨 Host 行）。
- ❌ 不做 HTTP 请求、TLS、重定向、cookie（那是 curl 的领域）。
- ❌ 不做把 `file:` URI 转成 OS 路径（那是 pathx `uri --decode` 的领域）。
- ❌ 不做 encode / decode / join / set 的 stdin；不做把 stdin 包成 JSON 数组；不做 `--read0` / NUL 记录协议。
- ❌ 不做配置文件、man 页、动态联网补全或自动安装脚本。
- ❌ 不做修改系统状态的操作，因此不提供 `--dry-run`。
- ❌ 不改 pathx / dnsx 行为与 golden。

> **v0.9 已从非目标移除**：parse 入口可重复 `--set` 已纳入 §2.5.1；缺省不加 `--set` 时仍与 v0.8 相同。动词 `set` 的位置 `key=value` 保留。

## 7. 依赖评估

### 7.1 库

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| `github.com/spf13/pflag` | CLI 解析（短/长 flag、`-vv` 计数） | 已在 `xutils-go/go.mod` 的 v1.0.x | 标准库 `flag`；Cobra | 与 sizex / retryx / waitx / portcheck / dnsx / emptyx / exitx / recentx 同一解析器；Cobra 对平坦工具过重 | N/A |
| `net/url` | URI 词法解析、`String()` 重建、`PathEscape` / `PathUnescape`、`ResolveReference` | 标准库 | 自写 RFC 3986 | 用户指定优先标准库；join 以 `ResolveReference` 为 oracle；set 以 `PathEscape` 重建 query | N/A |
| `golang.org/x/net/idna` | 注册名 host → A-label（ToASCII）与 `host_unicode`（ToUnicode） | `golang.org/x/net` v0.64.0，传递使用 `golang.org/x/text` v0.44.0 | 自写 punycode；`golang.org/x/net/idna` Registration 配置 | 标准库无 IDNA；Lookup 对齐浏览器查找；纯函数、不查网。禁止引入第二套 IDNA 库 | N/A |
| `encoding/json` | 机器轨 | 标准库 | — | `SetEscapeHTML(false)`，对齐 dnsx / exitx | N/A |

不引入 Cobra。不发网络请求。不把解析抽成跨工具共享库。

### 7.2 交叉点文件（实现阶段最小范围）

| 文件 | v0.10 | 说明 |
|------|------|------|
| `xutils-go/go.mod` / `go.sum` | 不改 | 补全脚本和消费测试不引入新模块 |
| `scripts/smoke/cases/urlx.ps1` | 改 | 版本和 JSON 均为 `0.10.0`，检查补全脚本。|
| `README.md` | 改 | 工具状态表 urlx 行升到 v0.10.0 |
| `docs/conventions.md` | 不改 | 不扩写全局规范 |
| `samples/generate.ps1` | 不改 | 分解器 / 编解码 / join / set / IDNA / ToUnicode / normalize / stdin / `--set` 无夹具依赖 |
| `xutils-go/internal/*` 共享提取 | 不提取 | 独立 `internal/urlx`；`--set` 不抽到 sizex 的 `internal/cli` |

不改 pathx / dnsx / sizex / exitx / recentx / logx 行为与 golden。

## 8. 发布配置（Go 线）

发布目标为 Windows x64 和 Linux x64。按[Go 质量检查](../development/go-quality.md)在目标平台验证。

```bash
CGO_ENABLED=0 GOOS=windows GOARCH=amd64 go build -o dist/urlx.exe ./cmd/urlx
CGO_ENABLED=0 GOOS=linux   GOARCH=amd64 go build -o dist/urlx     ./cmd/urlx
```

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `urlx.exe` |
| `linux-x64` | `urlx` |

- 目标版本 `0.12.1`，保留全部历史标签。本地附注标签与远端发布分层记录，不覆盖旧标签。
- `-V/--version` 输出 `urlx 0.12.1`。
- 项目位置：`xutils-go/cmd/urlx/` + `xutils-go/internal/urlx/{cli,core,output}`。
- 验证：`go test ./...` 与 `go vet ./...`；每条 `--help` 示例有对应测试（含 parse `--set` 与动词 set 的 href 相同）；人类轨与 `--json` 双覆盖。Windows 本机实跑；未在某平台实跑不得声称该平台运行通过。

## 9. 实现与测试要点

- 分层对齐 exitx / dnsx：`cli` 装配 pflag / 颜色 / 调度 / **stdin I/O**；`core` 做解析、编解码、join、set、IDNA ToASCII/ToUnicode 与 `--normalize` 并产出 `ParseReport` / `CodecReport` / `JoinReport` / `SetReport`；`output` 只渲染报告（单次 indented JSON；stdin `--json` 为 compact JSONL）。
- 解析纯函数化并单测：完整 HTTPS 分量、query 保序与重复键、`+` 不当空格、相对 URI、IPv6、UTF-8 百分号、空白拒绝、畸形 `http://[`、`file:` 不转路径。core `Parse("-")` 仍为相对路径。
- IDNA 纯函数化并单测：中文域名 → A-label（`例子.com` → `xn--fsqu00a.com`）写入 host 与 normalized，且 `host_unicode=例子.com`；已是 punycode 的 ASCII host 原样、`host_unicode` 为汉字；ASCII 非 `xn--` 时 `host_unicode` 等于 `host`；IPv6 不走 IDNA；非法 ToASCII → 退出码 3；ToUnicode 失败 → `host_unicode=null` 且退出 0。join / set 各至少一条 Unicode host。不触碰网络。
- `--normalize` 纯函数化并单测：`https://example.com:443/a` → 无 `:443`；`http://example.com:80` 剥 `:80` 且空 path 不补 `/`；非默认端口保留；缺省不加时 `String()` 仍含显式默认端口。IPv6 含 zone 剥默认端口时保留方括号。分量 `port` / `host_port` 仍反映原文。join / set 各至少一条剥 443。不触碰网络。
- 编解码纯函数化并单测：UTF-8 + 空格 → `%20`、`/` → `%2F`、二次编码、`+` 不当空格、非法百分号（`%ZZ` / 截断）、NUL、空字符串。
- join 纯函数化并单测：相对路径接到 HTTPS base、绝对 ref 忽略 base、query/fragment 按 RFC 3986、非法 URI（`http://[`）、未编码空白、缺参数/多余参数。
- set 纯函数化并单测：覆盖已有 key、追加新 key、同 key 后者覆盖、原 query 重复键只留首次位置、空 value、非法 URI、缺 pair / 不含 `=`、`PathEscape` 空格 → `%20`、保留 fragment。未改动段保留 `+`、无 `=` 旗标、`%2f` / `%2B` / `%zz`；`%61` 与字面 key `a` 视为同 key。
- parse `--set` 在 **cli** 层接到同一 `SetWith`：`urlx <url> --set q=xutils` 与 `urlx set <url> q=xutils` 的 href 字节级相同（含 `--json` 的 `result.href`）；encode/decode/join/动词 set 传 `--set` 退出 2；stdin `- --set` 人类轨每行 href、`--json` JSONL 且 `command=set`。
- stdin 批处理在 **cli** 层注入 `io.Reader` 并单测：两条 URL 人类轨两块 / `--json` 两行完整 envelope（非数组）；空行跳过；LF/CRLF 混用与最后一行无换行；某行非法 JSON `ok=false` 且进程退出码取最大；`-` 与位置参数混用退出 2 且不读 stdin；空 stdin 退出 0；encode / decode / set 的 `-` 当字面量且不读 stdin；单行内容超过 1 MiB 为 `io_error` 且尚未逐行输出。禁止把扫描当纯函数。
- 解析与编解码有 Go fuzz：不 panic；encode→decode 只在不含 NUL 的适用域要求往返；不要求任意 URL 文本与 `normalized` 逐字相等。诊断回显遮蔽 userinfo 非空密码。
- 命令级：进程内 `cli.Run`；人类轨与 `--json` 双覆盖；首 token 非 encode/decode/join/set 仍走 parse；单独字面量 `set` 不再当相对 URI。
- `--help` 每条示例均有对应测试（parse + JSON + encode + join + set + 中文域名 + `--normalize` 剥 443 + `xn--` A-label 人类轨含汉字 + stdin 两条 URL + stdin `--json` JSONL + parse `--set` 与动词 set href 相同 + Bash 补全脚本）。
- 跨平台显式用例：含 `?`/`#` 的字面量、IPv6 方括号、UTF-8 查询、相对 URI、未编码空白、百分号 encode、join 相对路径、set 覆盖 query、parse `--set`、中文域名 IDNA、ToUnicode、`--normalize` 剥默认端口、stdin CRLF。
- 保留 v0.1–v0.9 兼容性测试（本补丁仅将 `version` 身份同步为 `0.9.4`，其他 golden 数据保持）。v0.9.2 不新增 flag：未改动 query 原文保留；IPv6 剥默认端口保留方括号；人类轨错误与 `-v` 不打印明文密码，多 URL 诊断不再漏掉后一个 userinfo 密码。
## 10. v0.9.2 专属验收边界

Go `net/url` 按 RFC 3986（含兼容偏差）及其 RFC 6874 zone 支持解析，`ResolveReference` 负责相对引用；不宣称 WHATWG 或完整标准认证。注册名继续采用 x/net v0.57.0 的 idna.Lookup（UTS #46 / IDNA2008），x/text v0.40.0；pflag v1.0.10，go.mod/go.sum 不改。URI 词法仍委托标准库，不自造解析器。

已复现旧失败：`https://例子.com:/` 的 host_port/normalized 丢 `:`；`http://[fe80::1%25中文]:80/` 被误报非法 IDNA；合法 IPv6 的 zone 含 `xn--` 时 host_unicode 被错误送进 ToUnicode。修复只使适配满足既定“仅注册名 IDNA、保留原端口与 IPv6 zone”契约，正常结果的 input/password 保持原文，诊断脱敏规则不变。

本批必需 Windows/Linux（普通用户）同一已提交 SHA：完整module go mod verify、go test -json ./... -count=1、go vet ./...，CGO=0/trimpath/-s -w优化产物、version/help、十一帮助例、完整输入/处理/双轨/错误矩阵与原smoke。显式 URLX_TEST_BINARY 必须指向本次 dist；产物哈希在矩阵及smoke前后不变，日志与skip单列。stdin边界含BOM、LF/CRLF、EOF、空流、错误后继续、最大退出码、JSONL完整envelope与1MiB±1字节；非法参数用未就绪stdin证明读取前拒绝。macOS未实跑如实保留。

依据：[Go net/url](https://pkg.go.dev/net/url@go1.27.3)、[Go net/netip ParseAddr](https://pkg.go.dev/net/netip#ParseAddr)、[RFC 6874 §2](https://www.rfc-editor.org/rfc/rfc6874.html#section-2)。上游标准的后续状态不扩大本工具声明的标准库方言。

标准库边界实测：Go 1.27.3/1.27.2 的 net/url 接受原始 Unicode zone，但拒绝 zone 内百分号编码的非 ASCII 字节；String() 可能输出不能再次 Parse 的这类字符串。本工具保留标准库方言，不新增解码预处理。专属矩阵同时验证原始 Unicode 正例与百分号字节形式的 invalid_input 负例，不宣称任意 URI 文本往返。
