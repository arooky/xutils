# encx — 文本编码与换行检查/转换

> 状态：v0.1.1 已发布 · 技术栈：C++（CMake + vcpkg，C++ 线第三个工具）· 版本目标：0.1.1 · 日期：2026-09-17
> 遵循 [docs/conventions.md](../conventions.md) 全局契约
> CMake 根与 `scripts/smoke.ps1` / `.github/workflows/release-cpp.yml` 已追加 encx（§9.2）。vcpkg 追加 libiconv（仅 GBK）。

## 1. 一句话定位

encx 检查文本文件的编码、BOM 与换行，并在白名单内做编码转换或换行统一；**`inspect` 只读；`convert` / `newline` 会改文件，必须支持 `--dry-run`**。

核心边界（防止功能膨胀）：

- 只做「编码/BOM/换行的检查 + 有限转码 + 换行统一」，不做完整 iconv、不按哈希核对、不看文件头猜类型（hashx / headx，§6）。
- 编码白名单：`utf-8` · `utf-8-bom` · `utf-16le` · `utf-16be` · `gbk`。不开放任意编码名、`//TRANSLIT`、latin-1 / gb18030 / shift-jis。
- 检测确定性：BOM → UTF-16 启发式 → NUL 则 binary → 严格 UTF-8 → 合法 GBK → `unknown`。不引入 uchardet / ICU。
- `convert` 不统一换行；`newline` 编码感知（解码后改换行再按原编码+BOM 写回），禁止对 UTF-16 做 naive 字节替换。

## 2. 命令面

```
encx <subcommand> [options] <path>...
```

入口形态论证（conventions §1.1）：encx 包含多个独立操作（检查、转码、统一换行），子命令是动词、参数是名词。若做成平坦式，必然出现 `--convert` / `--newline` 等互斥动作型选项。故采用**子命令式**。

对标：GNU `iconv`、`dos2unix`/`unix2dos`、Notepad++「编码/换行」、PowerShell `Get-Content -Encoding`。xutils 侧把检查升格为 `inspect`，把写回分成 `convert` 与 `newline`，并强制 `--dry-run`。

JSON envelope 的 `command` 为子命令名（`inspect` / `convert` / `newline`）。

### 2.0 版本分期

| 阶段 | 子命令 / 能力 | 说明 |
|------|--------------|------|
| **v0.1（第一版）** | `inspect` `convert` `newline`；白名单五编码；`--dry-run`；目录递归；双轨输出 | 最小可用集，本文档定稿范围 |
| **v0.1.1（补丁）** | `utf-16le`/`utf-16be` 写回无 BOM（BOM 仅作 detect 信号）；`convert`/`newline` 遇 `-` 在写盘前退出 2 | 不扩命令面；对齐已有标签 `encx-v0.1.1` |
| v0.2+（扩展，仅记录不实现） | `find`、`--control-characters`、stdin 过滤器、gb18030、备份、`--exclude` | 见 §10 |

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 result 模型 |
| `-q, --quiet` | 只输出结果本身：`inspect` 每文件一行 `path encoding newline`；`convert`/`newline` 只打印发生（或 dry-run 将发生）变更的路径。JSON 轨不受 `-q` 影响。**-q 与 -v 同现时 -q 优先** |
| `-v, --verbose` | 详细模式，向 **stderr** 输出每文件 size / 检测备注；可叠加 `-vv`。stdout 结果轨不受 verbose 影响 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅点缀人类轨 Encoding/Newline 标签，无色时键名与取值仍在 |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `encx 0.1.1` |
| `--dry-run` | **仅 `convert` / `newline`**：报告将改哪些文件，不写盘。`inspect` 只读，不提供本 flag |

### 2.2 编码名

Canonical（JSON 与 `--from`/`--to` 输出一律小写）：

`utf-8` · `utf-8-bom` · `utf-16le` · `utf-16be` · `gbk`

接受的别名（解析后规范到 canonical）：`utf8`、`utf8-bom`、`utf-16-le`、`utf-16-be`、`UTF-8` 等大小写变体。`auto` 仅用于 `--from`（默认），表示走检测。非法名 → 退出码 **2**。

写回约定：

- `utf-8`：无 BOM；若源有 UTF-8 BOM 则剥离
- `utf-8-bom`：写入 `EF BB BF`
- `utf-16le` / `utf-16be`：**不写 BOM**（不以 `FF FE` / `FE FF` 开头）。BOM 只作为 `inspect`/`detect` 的识别信号（有则报 `utf-16le`/`utf-16be`；无则走 NUL 启发式）
- `gbk`：无 BOM

`utf-8` 与 `utf-8-bom` **严格区分**（`--expect-encoding` 亦然）。

### 2.3 `inspect <path>...` — 报告编码与换行

对每个路径：普通文件直接检查；目录递归普通文件（**不跟随**目录符号链接 / junction，对齐 hashx `manifest`）；文件符号链接跟随目标。

```bash
encx inspect samples/fixtures/tree/src/main.cpp
# → stdout 键值块：File / Encoding / Newline / BOM / Binary / Valid UTF8
# → 退出码 0
```

检测顺序（命中即停，确定性）：

1. 空文件 → `encoding=utf-8`，`newline=none`，`binary=false`，`valid_utf8=true`
2. BOM `EF BB BF` → `utf-8-bom`（其余字节决定 `valid_utf8`）
3. BOM `FF FE` → `utf-16le`；`FE FF` → `utf-16be`
4. 偶数长度且奇/偶位 NUL 启发式 → `utf-16le` / `utf-16be`（无 BOM）
5. 含 NUL → `binary`（`encoding` JSON 为 `null`）
6. 严格 UTF-8（含纯 ASCII）→ `utf-8`
7. 含高字节且字节结构合法 GBK → `gbk`
8. 其余 → `unknown`（`encoding` JSON 为 `null`）

换行：在**已解码文本**上统计 `\r\n` / `\n` / `\r`（CRLF 为一组）→ `lf` · `crlf` · `cr` · `mixed` · `none`。binary / unknown 的 `newline` 为 `none`。UTF-16 必须先解码，禁止只扫原始字节。

规则：

- 零个路径 → 用法错误 **2**（不隐式 stdin；stdin 必须显式 `-`）
- `-`：读 stdin **全部**字节；`size` 为已读长度
- 多路径 / 目录：**不 fail-fast**，最终退出码取各条目最大值
- 顶层路径不存在 **4**、无权限 **5**；空字符串路径 **3**
- 目录链接在遍历中跳过并 stderr 警告，计入 **1**（`partial_failure`）
- `--expect-encoding <name>` / `--expect-newline <lf|crlf|cr|none>`：该文件检测结果与期望不完全相等 → 该条目失败、退出码 **1**（`expect_mismatch`）
- `-q`：`path encoding newline`（缺失的 encoding 打 `-`）；失败条目不打 stdout，错误在 stderr
- 人类轨 Encoding 可用友好名（`UTF-8 with BOM`），JSON 只用 canonical

### 2.4 `convert <path>... --to <encoding> [--from auto|<encoding>] [--dry-run]` — 转码并写回

将文本转为 `--to` 指定白名单编码。默认 `--from auto`。缺 `--to` → **2**。

```bash
encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to utf-8-bom --dry-run
# → stdout: would convert ... : utf-8 -> utf-8-bom
# → 不写盘；退出码 0
```

规则：

- 无 `--dry-run`：就地改写（同目录临时文件再 replace；失败删除临时文件，不留半截目标）
- 有 `--dry-run`：只报告，字节与 mtime 不变
- 转码按 Unicode 码位，**不**改换行序列
- 输出字节与输入完全相同 → `changed=false`，不写盘，退出 **0**
- `--from auto` 且检测为 binary / unknown：该参数是**文件** → 条目 **3** `binary_file` / `unsupported_encoding`；该文件来自**目录遍历** → 跳过、警告、最终 **1**
- `--from` 显式指定：按该编码解码，失败 → **3** `decode_error`（目录内同为该条目失败，continue）
- 已是目标编码但 BOM/字节不同（例如 utf-8 → utf-8-bom）→ `changed=true`

### 2.5 `newline <path>... --to <lf|crlf|cr> [--from auto|<encoding>] [--dry-run]` — 统一换行

解码后替换已有换行序列，再按**原编码 + 原 BOM 策略**写回。缺 `--to` → **2**。`--to` 只接受 `lf` / `crlf` / `cr`。

```bash
encx newline samples/fixtures/tree/src/main.cpp --to crlf --dry-run
# → stdout: would rewrite newlines ... : lf -> crlf
# → 不写盘；退出码 0
```

规则：

- 不在文件末尾凭空增减换行（只改已出现的 `\r\n`/`\n`/`\r`）
- 已是目标换行 → `changed=false`，不写盘
- binary / unknown 策略同 `convert`
- UTF-16 必须走解码路径，禁止把 `0A` 当 LF 字节替换

### 2.6 stdin

| 场景 | v0.1 |
|------|------|
| `inspect -` | ✅ 检查 stdin 全部字节 |
| `convert` / `newline` 的 `-` | ❌ 不做（避免与就地写回语义冲突；v0.2 再做 stdout 过滤器） |
| 从 stdin **逐行读路径** | ❌ 不做 |

### 2.7 示例即契约（`--help` 内嵌，每条都有对应测试）

路径使用仓库夹具 `samples/fixtures/tree`（`samples/generate.ps1` 幂等生成）。`src/main.cpp` 为 UTF-8 无 BOM、LF。**convert / newline 示例必须带 `--dry-run`**，不改夹具。编码往返用测试临时文件，不改 `samples/generate.ps1`。

示例 1 — 检查：

```bash
encx inspect samples/fixtures/tree/src/main.cpp
# → Encoding: UTF-8；Newline: LF；BOM: -；Binary: false；Valid UTF8: true
# → 退出码 0
```

示例 2 — 换行 dry-run：

```bash
encx newline samples/fixtures/tree/src/main.cpp --to crlf --dry-run
# → would rewrite newlines ... : lf -> crlf
# → 退出码 0；文件字节不变
```

示例 3 — 转码 dry-run JSON：

```bash
encx convert samples/fixtures/tree/src/main.cpp --from utf-8 --to utf-8-bom --dry-run --json
# → envelope command=convert，files[0].changed=true，dry_run=true
# → 退出码 0
```

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 encx 触发场景。

| 退出码 | 含义 | encx 触发场景 |
|--------|------|----------------|
| 0 | 成功 | inspect 全部成功（含 expect 匹配）；convert/newline 全部写完或已是目标或 dry-run 报告成功 |
| 1 | 一般性失败 / 结果为否 | `--expect-*` 不匹配；目录遍历跳过（目录链接、内部 binary）；批次部分失败 |
| 2 | 用法错误 | 未知子命令/flag、缺路径、缺 `--to`、非法编码名/换行名、`convert`/`newline` 使用 `-` |
| 3 | 输入无效 | 空路径；单文件 binary/unknown 无法转；显式 `--from` 解码失败 |
| 4 | 资源不存在 | 顶层路径不存在 |
| 5 | 权限不足 | 顶层路径无权限 |
| 10-63 | 工具自定义 | 暂无占用 |
| 124 | 超时 | 预留（v0.1 不会出现） |

v0.1 实际可能出现的退出码：**0、1、2、3、4、5**。

报错策略：多路径 continue，最终取最大退出码。用法错误（2）在 I/O 前，`result=null`。

## 4. JSON 输出

### 4.1 Envelope

```json
{
  "tool": "encx",
  "version": "0.1.1",
  "command": "inspect",
  "ok": true,
  "result": { "files": [] },
  "error": null
}
```

出错（退出码 2）形状：`result=null`，`error.code="usage_error"`。部分失败时 `ok=false` 且保留 `result.files`。

### 4.2 各子命令 result schema

**`inspect`**：`result.files[]`

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `path` | string | 否 | 用户路径或 `目录参数/相对路径`（`/` 分隔相对段） |
| `ok` | bool | 否 | |
| `encoding` | string | 是 | canonical；binary/unknown 为 `null` |
| `newline` | string | 否 | `lf`/`crlf`/`cr`/`mixed`/`none` |
| `bom` | string | 是 | 小写 hex 无空格，无 BOM 为 `null` |
| `binary` | bool | 否 | |
| `valid_utf8` | bool | 否 | 仅 `utf-8` / `utf-8-bom` 且载荷合法时为 true |
| `size` | integer | 是 | 字节数；失败时 `null` |
| `error` | object | 是 | `{code,message}` 或 `null` |

**`convert`**：`result.dry_run`（bool）+ `files[]`：`path`、`ok`、`encoding_from`、`encoding_to`、`changed`、`error`。

**`newline`**：`result.dry_run` + `files[]`：`path`、`ok`、`encoding`、`newline_from`、`newline_to`、`changed`、`error`。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `not_found` · `permission_denied` · `decode_error` · `unsupported_encoding` · `binary_file` · `expect_mismatch` · `partial_failure` · `io_error`

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag/参数组合、缺 `--to`、`convert`/`newline` 接到 `-` |
| `invalid_input` | 3 | 空路径 |
| `not_found` | 4 | 顶层不存在 |
| `permission_denied` | 5 | 顶层无权限 |
| `decode_error` | 3 | 按指定/检测编码解码失败 |
| `unsupported_encoding` | 3 | `--from auto` 得到 unknown（文件） |
| `binary_file` | 3 | `--from auto` 得到 binary（文件） |
| `expect_mismatch` | 1 | inspect 期望不匹配 |
| `partial_failure` | 1 | 目录跳过或批次部分失败 |
| `io_error` | 1 | 读写中途失败 |

## 5. 平台与编码规则

- 命令行与路径按 UTF-8 处理（conventions §4）。Windows 宽命令行转 UTF-8；打开文件用 Unicode API。Windows 同时接受 `/` 与 `\`。
- 长路径 `>260`：必要时加 `\\?\`。
- 始终按**二进制**读写；Windows 不得用文本模式 ifstream（避免擅自改换行）。
- 文件内容**不是**「一律当 UTF-8」：encx 显式声明处理其它编码（conventions §4 例外）。
- GBK 仅经 libiconv 的 `GBK` 名，不暴露其它 iconv 编码。
- Linux/macOS：v0.1 在 win-x64 实跑；其它平台交叉编译成功 ≠ 运行验证通过。

## 6. 非目标

- ❌ 完整 iconv（任意编码名、`//TRANSLIT`、latin-1 / gb18030 / shift-jis 等）
- ❌ 哈希/清单/核对（hashx）；文件头魔数（headx）；体积统计（sizex）
- ❌ `find`、`--control-characters`、`--backup`、glob / `--exclude`
- ❌ `convert`/`newline` 的 stdin 过滤器（v0.2）
- ❌ 抽取 `xutils-cpp/libs/`（会改 hashx/headx；本版禁止碰已发布工具）
- ❌ 改 `samples/generate.ps1`、`docs/conventions.md`
- ❌ man / shell 补全；AI 增强层

## 7. 架构

分层对齐 hashx/headx（conventions §14 的 C++ 翻译）。**不**提取 `libs/`。

```
xutils-cpp/
├─ CMakeLists.txt              # 交叉点：追加 apps/encx 与 tests/encx
├─ vcpkg.json                  # 追加 libiconv
├─ apps/encx/
│  ├─ CMakeLists.txt           # find_package(Iconv) 仅此处
│  └─ src/
│     ├─ main.cpp
│     ├─ cli/                  # CLI11 子命令、--dry-run、帮助示例
│     ├─ core/                 # 检测、UTF 编解码、换行、GBK、写回；禁 CLI11
│     └─ output/               # 双轨；nlohmann-json 只出现在本层
└─ tests/encx/
```

### 7.1 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | 子命令与保留 flag | vcpkg `cli11` 已有 2.x | 手工 getopt | conventions §5；不新增 CLI 库 | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 已有 3.x | 手写拼接 | 与 hashx/headx 同源；仅 output 层 | N/A |
| libiconv | 仅 GBK ↔ UTF-8 | vcpkg `libiconv` | Win32 CP936 + POSIX iconv 分派；ICU | 一条 API 覆盖三平台 GBK；白名单只开放 `GBK`，不是完整 iconv 产品面。ICU 过重 | N/A |
| doctest | 单测与命令级驱动 | vcpkg `doctest` 已有 2.x | Catch2 | 与 hashx 一致。**仅测试，不入发布物** | N/A |
| C++20 标准库 | filesystem / 二进制 I/O | 实现自带 | simdutf | UTF-8/16/BOM/换行手写（学习点）；不另加 UTF 库 | N/A |

根 `CMakeLists.txt` 不把 `find_package(Iconv)` 做成全局依赖。OpenSSL 仍只给 hashx。本机 `VCPKG_ROOT` 用 scoop vcpkg。

## 8. 测试计划

### 8.1 核心单元测试

- 空缓冲 → utf-8 / none / valid_utf8
- UTF-8 BOM；UTF-16LE/BE encode 不以 BOM 开头，无 BOM 仍能 detect + decode 往返
- 严格 UTF-8 拒绝过长编码
- LF / CRLF / mixed 检测与 `rewrite_newlines` 不在末尾添换行
- GBK「中文」往返（libiconv）
- 含 NUL → binary

### 8.2 命令级 golden

- §2.7 三条示例逐条对应；convert/newline dry-run 后夹具字节不变
- `-q` inspect 一行三列
- `--expect-encoding utf-8` 成功；对 utf-8-bom 文件 expect utf-8 → 1
- `--json` envelope 字段
- 零路径 / 未知 flag / 缺 `--to` → 2
- `convert` / `newline` 路径含 `-` → 2（`usage_error`）；不带 `--dry-run` 时夹真实文件，断言写盘前退出、字节不变
- 不存在 → 4
- 临时文件：utf-8 → utf-8-bom 实写再 inspect；newline LF→CRLF 实写；binary 单文件 convert → 3
- `--help` 示例字符串与测试一一对应
- Windows `/` 与 `\` 打开同一文件 encoding 相同

### 8.3 smoke

`scripts/smoke.ps1`：`ValidateSet` 含 `encx`；`-V`、inspect 夹具、`newline --dry-run`。CI `release-cpp.yml` 追加 `encx-v*`。

## 9. 发布

### 9.1 单文件二进制

- 产物：`encx.exe` / `encx`。win-x64 优先。C++ 不交叉编译作为发布手段。
- `-V/--version` 输出 `encx 0.1.1`。独立附注标签 `encx-v0.1.1`。
- 语言标准：C++20。

| 目标 | 产物命名 |
|------|----------|
| `win-x64` | `encx.exe` |
| `linux-x64` / `osx-arm64` | `encx` |

### 9.2 交叉点登记

| 路径 | 本版改动 |
|------|----------|
| `xutils-cpp/CMakeLists.txt` | `add_subdirectory(apps/encx)` + `tests/encx` |
| `xutils-cpp/vcpkg.json` | 追加 `libiconv`；description 含 encx |
| `.github/workflows/release-cpp.yml` | tags 增加 `encx-v*` |
| `scripts/smoke.ps1` | `ValidateSet` 加 `encx` 与 3 条用例 |
| `README.md` | 目录表一行 + 注脚 C++ 线已含 encx |
| `samples/generate.ps1` | 不改 |
| `docs/conventions.md` | 不改 |
| `xutils-dotnet/**`、`xutils-go/**`、hashx/headx 源码 | 不碰 |

## 10. 未来演进（先记录，不实现）

| 演进项 | 说明 | 归属 |
|--------|------|------|
| `find --not utf-8` | 扫描非 UTF-8 | v0.2 |
| `--control-characters` | inspect 不可见字符 | v0.2 |
| stdin convert/newline | 过滤器写 stdout | v0.2 |
| gb18030 / latin-1 | 扩大白名单，仍非完整 iconv | 按需 |
| `--backup` | 写回前留 `.bak` | 按需 |
| `--exclude` / glob | 目录过滤 | 按需 |
| man / completion | 对齐 pathx | 按需 |
