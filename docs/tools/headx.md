# headx — 面向结构的文件头查看器

> 状态：v0.16.1 · 技术栈：C++（CMake + vcpkg）· 版本目标：0.16.1 · 日期：2026-12-23

[日常用法与示例](../user/tools/headx.md) · [源码版本核对](../workflow/version-index.md)

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## 现行契约

直接给路径，或用 `headx -` 查看标准输入。默认按文件头识别类型，`-q` 只显示类型，`--hex N` 预览 1 至 4096 字节。读取成功但类型未知时，`unknown` 仍是成功结果。识别文件头无法证明文件完整。

- 位置参数 `-` 所指的[标准输入](#25-stdin)最多使用 64 KiB 前缀。可定位的文件允许按格式进一步读取。查看 ZIP 条目、PNG 块或可执行文件结构前，先核对 §2.7–2.20 的格式条件与读取上限。
- [退出码](#3-退出码表)和 [JSON 字段](#4-json-输出)区分未知类型、选项不适用和读取失败。多路径调用还应逐项检查。
- [非目标](#6-非目标)排除完整解码、解压与写回。§10 中 `--guess` 属于候选，完整十六进制转储仍在范围之外。

### v0.16.1 路径清单的读取上限

在 GNU coreutils 8.32 中，`wc --files0-from=paths.bin` 依次统计每项的行数、单词数和字节数，重复项重复计数，空项报错退出 1，缺少最后的 NUL 仍会处理末项。Headx 保留字面路径及顺序，要求每项完整结束，清单无效时不处理任何目标。按清单顺序保留重复路径，逐目标错误和 ZIP 诊断互不影响。

- 以转为系统路径前的原始 UTF-8 字节计。单项不含终止 NUL 最多 96 KiB，可以容纳 [Windows 扩展路径](https://learn.microsoft.com/en-us/windows/win32/fileio/maximum-file-path-limitation)约 32767 个 UTF-16 单元转为 UTF-8 时所需的空间（每单元至多 3 字节），也覆盖 [Linux PATH_MAX](https://github.com/torvalds/linux/blob/master/include/uapi/linux/limits.h)。系统和文件系统仍可拒绝更短的路径。
- 整单含全部 NUL 最多 16 MiB（256 个 64 KiB 读块），最多 100000 项，重复项逐项计。参考 ZIP 目录已采用的 100000 项规模，16 MiB 可容纳 100000 个平均占用约 167 字节的记录，另限项数以防极短路径生成数百万个结果对象。上限仅约束清单输入，不含格式详情及输出开销。超过任一上限返回 `invalid_path` / 3 和相应上限，`result=null`。按完整 NUL 记录拆批，每批独立核对结果与退出码。
- 先检查用法和来源。普通文件在已校验的同一句柄上先查大小，超过整单上限直接拒绝。实际读取也累计计量，标准输入不必读到超限数据的结尾。依次校验记录，末项先验 UTF-8 再判断是否缺 NUL。读取失败按 `io_error` / 1 处理，不把失败当空清单。合法清单按已知项数一次预留报告槽位。
- 验收核对单项、累计和项数恰到上限及超一，文件和标准输入跨块 UTF-8、空项、读取失败、畸形末项与重复路径。另用相同普通 Release 输入对照峰值工作集与读取量，区分成功路径和超限拒绝。

### v0.16.0 ZIP 中央目录诊断

`headx --entries --diagnose demo.zip` 在文件名之前说明能否列全当前可读范围内的 ZIP 中央目录。识别文件头成功仍返回 0。批量检查时逐文件查看结论，`-q` 仍只显示类型。单独给 `--diagnose` 返回 2 和 `usage_error`，不读取路径清单。非 ZIP 忽略这对选项。

在准备好的普通 ZIP 上，`zipinfo demo.zip` 会列出条目、属性和归档统计。对同一批自建样本，Info-ZIP 提示空包并返回 1，中央目录签名损坏时返回 3，缺少结束记录时返回 9。Headx 保留只读识别任务的退出码，另给出可解释的目录状态。判定依据见 [PKWARE APPNOTE §4.3.12–4.3.16](https://pkware.cachefly.net/webdocs/casestudies/APPNOTE.TXT)。不检查本地头与目录逐项一致、正文、解压结果或 CRC。

### v0.15.0 只读 NUL 路径清单

`headx --files0-from <文件|-> [选项]` 与 Linex 的同名选项使用相同输入格式。可用 `headx --files0-from paths.bin --json` 读取查找结果。只传一次，不能同时指定位置路径（包括 `--` 后面的路径和单独的 `-`）或工件命令，误用返回 2。识别和结构选项仍按每个文件生效，包括 `--hex N` 与 `--entries`。

- 清单来源是普通文件或 `-` 指定的标准输入。读取文件时在已打开的句柄上复核类型并拒绝末段链接、目录和设备。逐项按严格 UTF-8 解释，每项都须以 NUL 字节终止，不去 BOM、空白或换行。以当前工作目录为基准，依次处理，保留重复。清单内容不再解析选项、工件命令或响应文件，`-` 也指字面文件。原有位置参数 `-` 的标准输入行为不变。
- 在处理任何目标前完整验证清单，内存占用与清单大小相关。空文件表示零个目标，成功时 `result.files=[]`，无默认扫描。空项、缺末尾 NUL、来源类型错误返回 `invalid_path` / 3，非法 UTF-8 返回 `invalid_encoding` / 3。清单不存在、权限不足、读取失败依次为 `not_found` / 4、`permission_denied` / 5、`io_error` / 1。清单失败时 JSON 的 `result=null`，人读模式只向 stderr 写诊断。
- 合法清单沿用原有双轨报告与逐项错误处理，单项失败不阻断后项，混合成败沿用 `partial_failure` 和原退出码优先级。目录仍按单项错误处理，不递归。路径含控制字符时推荐使用 `--json`。

**历史记录**按原版本保留。§2 的子节版本标注用于追溯功能来源，旧版验收目标仅适用于当时的交付。参见[长文维护入口](../development/contract-layers.md)。

<details>
<summary>近期版本记录与设计依据（保留对应版本的范围和验收条件）</summary>

## v0.14.4 日常用法

用自备 ZIP 核对文件头和目录条目，明确只读识别无法验证文件完整性。根帮助先列准备步骤和示例，再列完整选项。人类轨对未知选项指出具体参数，JSON 保留原有解析消息。沿用原有选项、数据布局、JSON 字段及退出码。双平台测试和实物核对见验收记录。

## v0.14.3 Windows 控制台

在正常返回前刷新结果与诊断，恢复本次调用切换的控制台输入和输出代码页。帮助、版本与用法错误也遵循此规则。重定向字节和命令接口保持不变。强制终止和其他进程同时修改共享控制台的情况不保证隔离。见本次记录。
> CMake 根与 `.github/workflows/release-cpp.yml` 的 `headx-v*` 已覆盖。不新增 vcpkg 依赖。平坦式 `headx [options] <path>...` 已按本文契约实现。

本文面向维护者，记录命令契约、格式边界和验收依据。日常使用先看 `headx --help`；直接传文件路径即可查看类型，用 `--entries` 查看 ZIP 文件名，用 `--hex N` 预览文件开头。

## v0.14.2 任务、缺口与停止条件

保留平坦式查看入口、显式stdin、多文件继续、quiet/JSON及所有格式和既有结构读取预算，不新增操作或格式。本包为兼容补丁，改正误导帮助与实际文件打开竞态；必要支撑和同根因回归随包交付。

| 用户任务 | 默认/stdin/多输入 | 筛选与输出 | 恢复与补全 | 本版补齐 |
|---|---|---|---|---|
| 判断未知文件类型并预览有限头部 | 直接路径、显式-及多路径已支持 | -q只类型、--hex有限预览、--json；按调用者给出的路径查看，不引入目录扫描或结果过滤新动作 | 缺失项继续，三shell路径补全 | 根帮助真实例、任务化错误、同句柄类型和元数据检查 |
| 查看已识别容器或可执行文件的结构 | 相同入口，stdin限已读前缀，文件可seek必要字段 | ZIP entries、PNG chunks、PE/PE-links、WASM sections/custom-names、Mach-O load-commands/links，保持原预算和格式差异 | 多格式不适用选项按既有契约；明确--pe的非PE错误，补全原flag | 用真实ZIP/PNG/WASM例展示能力；子帮助/手册两条以上可执行例并逐例验证 |

根帮助回答用途、最短命令和常用选项，不堆补丁历史、机器轨/envelope术语或完整保留退出码。completion/man独立帮助；解析错误补可执行的纠错入口。三shell生成与实际消费均验收，不用长手册代替任务成功。

安全重点：路径与链接按实际打开的句柄验证普通文件并读取；POSIX非阻塞打开后fstat，Windows检查磁盘类型/目录属性，元数据也取同一对象。保留链接跟随、空文件/空stdin区别以及随机访问格式的远偏移预算。旧检查后重开窗口先实测FIFO替换红再修，不把推断写成已复现。格式尺寸/偏移/稀疏文件、异常关闭、只读保全及秘密不额外暴露使用自建夹具验证。业务文件变化不承诺不可变快照。

主README、tool-status/baseline和CI由父统一维护；macOS未实跑单列。

本版补充已复现的输出错误：Windows 已安装产物的帮助、版本、补全、手册及业务输出在读端关闭后未返回输出失败。所有命令在返回前检查 C++ 标准流与工件使用的 C stdio 刷新状态；输出失败返回 1，诊断写 stderr。Unix 保留系统 SIGPIPE 行为。修复前证据与最终产物断管回归分别保留，不把用法错误原有退出码当作输出成功。

</details>

## 1. 一句话定位

headx 根据文件头部魔数与少量固定偏移字段，报告文件的结构类型（文本 / JSON / PE / ELF / Mach-O / WASM / PNG / JPEG / GIF / WebP / BMP / TIFF 等）；对 zip 可用 `--entries` 列出中央目录文件名，对 png 可用 `--chunks` 列出 IHDR 之后的 chunk 类型与长度，对 pe 可用 `--pe` 列出节表与导入 DLL 名，可用 `--pe-links` 列出 delay-load DLL 与导出摘要、名称，对 wasm 可用 `--sections` 列出 section 的 id、偏移与 payload 长度，并可用 `--custom-names` 读取自定义节名称，对 thin Mach-O 可用 `--load-commands` 列出 load command 的 cmd、偏移与 cmdsize，可用 `--macho-links` 列出依赖库、install name 与 rpath，并可用 `--hex N` 预览已经读入的原始前缀。**默认只读，不创建、不覆盖、不删除、不解压任何文件。**

核心边界（防止功能膨胀）：

- 只做「看文件头猜类型 + 抽出少量头部字段」；zip 的 `--entries` 只读中央目录文件名，不解码压缩流、不校验 CRC、不列大小/方法。png 的 `--chunks` 只列 IHDR 之后的类型与长度，不校验 CRC、不解码 tEXt / IDAT。`--pe` 只列节表三字段与导入 DLL 名，不解析 thunk / 导入符号。Mach-O 缺省只读魔数与少量头字段（thin：cpu / filetype；fat：nfat_arch）；`--load-commands` 只索引 thin 的 load command 头数值（`cmd` / `offset` / `size`）。`--macho-links` 在同一次遍历里只读取七种动态链接命令的名称与版本字段，不解码 fat slice，不展开 `@rpath`，不建依赖图。WASM 缺省只读 8 字节魔数与 version；`--sections` 只索引 section 头的数值（`id` / `offset` / `size`）。`--custom-names` 必须与 `--sections` 同用，且只对 `id=0` 读取 payload 开头的名称；不解析 name 节内部、export、function 或 code，也不做完整模块合法性判断。WebP 只读 `RIFF....WEBP` 与 VP8 / VP8L / VP8X 宽高，不解码像素、不列 ANMF 动画帧。BMP 只读文件头后的 DIB 固定字段；TIFF 只读四字节大小端与版本魔数，不遍历 IFD。
- `--hex N` 只预览已经读入的原始前缀（§2.18）。不做完整 hexdump：无偏移选择、无 ASCII 栏、无反向转换，也不解析 WASM export。
- 不按扩展名猜测类型；扩展名只是路径的一部分，识别一律看内容。
- 不递归目录：路径必须是普通文件或显式 `-`（stdin）。
- 不做编码转换（那是 encx）、不做哈希（那是 hashx）。

## 2. 命令面

```
headx [options] <path>...
```

入口形态论证（conventions §1.1）：headx 只有一个核心动作——「查看文件头部结构」。参数是名词（文件路径），选项是修饰（`--json`、`-q`、`--entries`、`--chunks`、`--pe`、`--sections`、`--custom-names`、`--load-commands`、`--macho-links`、`--pe-links`、`--hex`）。另有工件命令 `completion` 与 `man`，不读取业务文件。早期方案中的 `--pe` / `--hex` / `--chunks` 是对同一动作的修饰，不是另一套动词。若做成 `headx pe` / `headx png` 子命令，会把类型名升格成动词，并引入大量互斥动作选项。故采用**平坦式**。

对标：Unix `file`(1)、`unzip -Z1`（仅文件名列表；**不对标**完整 unzip / `xxd` / `pngcheck` / dumpbin）。xutils 侧把 `file` 的「类型 + 少量结构字段」做成双轨输出。

JSON envelope 的 `command` 字段恒为工具名 `headx`（对齐 sizex / timex / retryx / waitx 平坦式惯例）。

<details>
<summary>历史版本分期与兼容说明（§2.0）</summary>

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 平坦式多路径；识别 empty / pe / elf / png / jpeg / gif / zip / pdf / json / text / unknown；只读；双轨输出 | 最小可用集 |
| v0.1.1（已发布补丁） | 可 seek 的 PE：`e_lfanew` 超出 64 KiB 前缀窗时 seek 到该偏移，只再读 94 字节 PE 头，不读中间空洞 | 不扩命令面；对齐已有轻量标签 `headx-v0.1.1`（本版不覆盖） |
| v0.2（已发布） | `--entries`：对判定为 zip 的文件列出中央目录文件名（只读，不解压） | 已发布 `headx-v0.2.0`（本版不覆盖） |
| v0.3（已发布） | `--chunks`：对判定为 png 的文件列出 IHDR 之后的 chunk 类型与长度（只读） | 已发布 `headx-v0.3.0`（本版不覆盖） |
| v0.4（已发布） | `--pe`：对判定为 pe 的文件列出节表与导入 DLL 名（只读摘要） | 已发布 `headx-v0.4.0`（本版不覆盖） |
| v0.5（已发布） | Mach-O：识别 32/64、thin/fat；报告 cpu / filetype 或 nfat_arch；`kind=macho`；无新 flag | 已发布 `headx-v0.5.0`（本版不覆盖） |
| v0.6（已发布） | WASM：识别 `\0asm` + little-endian version；`kind=wasm`；JSON `wasm.version`；无新 flag | 已发布 `headx-v0.6.0`（本版不覆盖） |
| v0.7（已发布） | WebP：识别 `RIFF....WEBP`；`kind=webp`；JSON `webp.width` / `webp.height`（读不出则为 `null`）；无新 flag | 已发布 `headx-v0.7.0`（本版不覆盖） |
| v0.7.1（已发布） | 无新格式、无新 flag | 可 seek 的 `e_lfanew` 先校验文件大小与 `streamoff`；合法远偏移只 seek 并读取 PE 头，不按偏移分配空洞；`rva_to_off` 区间用 64 位，避免 uint32 加法回绕。已发布 `headx-v0.7.1`（本版不覆盖） |
| v0.7.2（已发布补丁） | 无新格式、无新 flag | 直接路径与符号链接目标都必须是普通文件。FIFO、socket、字符/块设备等非普通文件立即退出码 **3** / `invalid_input`，不打开。显式 `-` 仍可读管道。已发布 `headx-v0.7.2`（本版不覆盖） |
| v0.8（已发布） | BMP 与 TIFF/BigTIFF 只读头识别；无新 flag | BMP 输出宽、高、位深；TIFF 输出字节序与 BigTIFF 标记；不遍历 IFD、不解码像素。已发布 `headx-v0.8.0`（本版不覆盖） |
| v0.9（已发布） | `--sections`：WASM version=1 的有边界 section 索引 | 每项 `id` / `offset` / `size`；自定义段只记 id；不解析 payload。见 §2.15。已发布 `headx-v0.9.0`（本版不覆盖） |
| v0.10（已发布） | `--load-commands`：thin Mach-O 的有边界 load command 索引 | 每项 `cmd` / `offset` / `size`；fat 为空数组；不解析命令内容。见 §2.16。已发布 `headx-v0.10.0`（本版不覆盖） |
| v0.11（已发布） | `--custom-names`：WASM v1 自定义节名称 | 必须与 `--sections` 同用；只读 `id=0` payload 开头的 u32 LEB 长度与严格 UTF-8 名称。见 §2.17。已发布 `headx-v0.11.0`（本版不覆盖） |
| v0.12（已发布） | `--hex N`：预览已读原始前缀 | N 为十进制整数 1–4096。只编码已有前缀的前 `min(N, 前缀长度)` 字节。见 §2.18。已发布 `headx-v0.12.0`（本版不覆盖） |
| v0.12.1（已发布） | 无新格式、无新 flag | 空 stdin 已读 0 字节时仍是 `empty`、退出码 0，`size` 与 `modified` 保持 null。已发布 `headx-v0.12.1`（本版不覆盖） |
| v0.13.0（已发布） | `--macho-links`；`completion` / `man` | thin Mach-O 的依赖库、install name 与 rpath。见 §2.19。工件命令只输出静态脚本或 roff |
| v0.14.0（已交付） | `--pe-links` | PE delay-load DLL 与导出表摘要、导出名。见 §2.20；帮助、补全、man 与测试同轮交付 |
| v0.14.1（已交付） | shell 补全修复 | 数值参数、参数结束、特殊路径和光标上下文；真实 shell 回归及版本来源收口，见 §2.21 |
| **v0.14.3** | Windows 控制台 | 返回时恢复代码页 |
| **v0.14.2** | 真实常用任务帮助与文件打开安全 | 根/子帮助真实格式示例、任务语言和同句柄文件检查，保留既有格式及输入范围 |
| v0.15+（扩展，仅记录不实现） | `--guess` 置信度、完整 hexdump、依赖图与 `@rpath` 展开 | 见 §10 |

v0.7.2 兼容：目录仍 `is_directory` / **3**，缺失仍 **4**，权限仍 **5**。普通文件与指向普通文件的符号链接继续打开并跟随。直接路径或符号链接目标若不是普通文件，该条目退出码 **3**（`invalid_input`），在 `file_size` 与打开之前返回，不因 FIFO 阻塞。显式 `-` 的 stdin 仍按管道读取前缀。多路径仍不 fail-fast：最终退出码取各条目最大值；成功与失败并存时 envelope `error.code="partial_failure"`。保留 v0.7.1 的 PE 远偏移与 RVA 区间修复。

v0.8.0 兼容：命令面、退出码、`--entries` / `--chunks` / `--pe` 语义与 v0.7.2 一致；envelope `version` 升为 `0.8.0`，每个文件对象新增固定键 `bmp` / `tiff`（非对应 kind 时为 `null`）。BMP/TIFF 使用与普通文件相同的前缀规则，stdin 与路径输入同源；`-q` 仍只输出 kind。BMP/TIFF 上使用 `--pe` 与其它非 PE 一样返回退出码 **3**。不新增依赖或 workflow。保留全部既有格式、PE 远偏移、RVA 区间与非普通文件测试。

v0.9.0 兼容：不开 `--sections` 时，人类轨与 JSON 与 v0.8.0 同形（envelope `version` 升为 `0.9.0`），`wasm` 仍只有 `version`，**不**出现 `sections`。`--sections` 只对 `kind=wasm` 生效，其它格式忽略。`-q` 仍只输出 kind。`--pe` 的「非 PE → 退出码 3」优先于 `--sections` 的忽略语义。不新增依赖或 workflow。已交付的 BMP/TIFF 识别不重做。

v0.10.0 兼容：不开 `--load-commands` 时，人类轨与 JSON 与 v0.9.0 同形（envelope `version` 升为 `0.10.0`），`macho` **不**出现 `load_commands`。`--load-commands` 只对 `kind=macho` 生效，其它格式忽略；fat 输出空数组。`-q` 仍只输出 kind。`--pe` 的「非 PE → 退出码 3」优先于 `--load-commands`。打开与基础读取错误保持原退出码。`bytes_read` 沿用既有口径，seek 跳过的 payload 不计入。不新增依赖或 workflow。

v0.11.0 兼容：不开 `--custom-names` 时，人类轨与 JSON 与 v0.10.0 同形（envelope `version` 升为 `0.11.0`），`wasm.sections[]` 仍只有 `id` / `offset` / `size`。`--custom-names` 必须与 `--sections` 同时出现，否则在读取前退出码 **2**。二者同时出现时，只对 wasm v1 的 `id=0` 增加 `name`（失败为 JSON `null`）；非 wasm 不新增字段。`-q` 仍只输出 kind。`--pe` 的「非 PE → 退出码 3」优先。名称失败不改变退出码。不新增依赖或 workflow。

v0.12.0 兼容：不开 `--hex` 时，人类轨与 JSON 与 v0.11.0 同形（envelope `version` 升为 `0.12.0`），成功条目**不**出现 `hex`。`--hex N` 只把已读前缀的前 `min(N, 前缀长度)` 字节写成小写连续 hex；空前缀为 `""`。未开启或该条目失败时省略该键，不写 `null`。人类轨在既有字段之后追加 Hex 段，每行 16 字节；`-q` 仍只输出 kind；同时 `--json` 时只输出 JSON。缺值、重复、非法或越界在任何 I/O 之前退出码 **2**。不为 `--hex` 额外读取、seek 或 drain，不改变 `bytes_read`。远偏移 PE 的 `hex` 来自 seek 之前的原始前缀，不是改写 `e_lfanew` 后的紧凑缓冲。`--sections` / `--custom-names` / `--pe` 的字段与读取口径不变。不新增依赖或 workflow。

v0.12.1 兼容：命令面、退出码与 `--hex` 口径与 v0.12.0 相同，envelope `version` 升为 `0.12.1`。显式 `-` 且已读 0 字节时 `kind=empty`、退出码 0，`size` 与 `modified` 为 null；人类轨 Size / Modified 为 `-`。大小已知为 0 的普通文件仍为 `kind=empty` 且 `size=0`。零个路径仍是用法错误 2，不隐式读 stdin。非空 stdin 的 `size` / `modified` 仍为 null。`--hex` 对空前缀仍是 `""`，不额外读取，不改变格式判断。不新增依赖或 workflow。

v0.13.0 兼容：不开 `--macho-links` 时，人类轨与 JSON 与 v0.12.1 同形（envelope `version` 升为 `0.13.0`），`macho` **不**出现 `links`。`--macho-links` 可单独使用，也可与 `--load-commands` 同用；二者共用一次命令遍历。只对 `kind=macho` 生效，其它格式忽略；fat 的 `links` 为 `[]`。`-q` 仍只输出 kind。`--pe` 的「非 PE → 退出码 3」优先。名称失败不改变退出码。`completion` 与 `man` 是工件命令：第一个位置参数恰好是这两个词时不把它们当路径；检查同名文件用 `headx -- man` 或 `headx ./man`。不新增依赖或 workflow。

v0.14.0 兼容：不开 `--pe-links` 时输出字节与 v0.13.0 相同，只升 envelope / 工件版本号。`pe` 不出现 `delay_imports` / `exports`，也不为它额外 seek。该 flag 可单用或与 `--pe` 同用；非 pe 忽略，`pe` 仍为 null。`--pe` 本身的非 PE → 3 语义不变。无新依赖。

</details>

### 2.1 全局 flag（继承全局契约）

第一个位置参数为 `completion` 或 `man` 时输出静态工件。检查同名文件时使用 `headx -- man` 或 `headx ./man`。

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4），与人类轨来自同一 `InspectReport` |
| `-q, --quiet` | 只输出结果本身：人类轨每文件一行 `kind`（多文件仍一行一个）。JSON 轨不受 `-q` 影响。**-q 与 -v 同现时 -q 优先**。`--entries` / `--chunks` / `--pe` / `--sections` / `--custom-names` / `--load-commands` / `--macho-links` / `--pe-links` / `--hex` 不改变 `-q` 形状（脚本用 JSON 取 `zip.entries` / `png.chunks` / `pe.sections` / `pe.imports` / `wasm.sections` / `macho.load_commands` / `macho.links` / `hex`） |
| `-v, --verbose` | 详细模式，向 **stderr** 输出每文件 `bytes_read` 与识别备注；可叠加 `-vv`。stdout 结果轨不受 verbose 影响 |
| `--no-color` | 禁用颜色；检测顺序 `--no-color` flag > `NO_COLOR` 环境变量 > 非 TTY 自动禁用（conventions §3.3）。颜色仅用于人类轨 `Kind` 标签点缀，无色时仍打印 `Kind:` 行，信息不丢失 |
| `--entries` | 对判定为 `zip` 的文件，从中央目录列出文件名（§2.7）。非 zip 忽略该 flag，行为与默认嗅探相同 |
| `--diagnose` | 与 `--entries` 同用，解释 ZIP 中央目录的读取结果和上限（§2.7）。 |
| `--chunks` | 对判定为 `png` 的文件，列出 IHDR 之后的 chunk 类型与长度（§2.8）。非 png 忽略该 flag，行为与默认嗅探相同。与 `--entries` 互不排斥，按 kind 各自生效 |
| `--pe` | 对判定为 `pe` 的文件，列出节表与导入 DLL 名（§2.9）。**非 pe（嗅探已成功）→ 该条目退出码 3**，不忽略。与 `--entries` / `--chunks` / `--sections` / `--custom-names` / `--load-commands` / `--macho-links` 互不排斥；`--pe` 的「非 PE → 3」优先于后六者的忽略语义 |
| `--sections` | 对判定为 `wasm` 的文件，列出 section 索引（§2.15）。非 wasm 忽略该 flag，行为与默认嗅探相同。与 `--entries` / `--chunks` 互不排斥，按 kind 各自生效 |
| `--custom-names` | 与 `--sections` 同用时，为 wasm v1 的自定义节读取名称（§2.17）。单独出现（没有 `--sections`）为用法错误，读取前退出码 **2**。非 wasm 不新增字段 |
| `--load-commands` | 对判定为 `macho` 的文件，列出 thin load command 索引（§2.16）；fat 输出空数组。非 macho 忽略该 flag，行为与默认嗅探相同。与其它列表 flag 互不排斥，按 kind 各自生效。与 `--macho-links` 同用时只遍历一次 |
| `--macho-links` | 对判定为 `macho` 的文件，列出 thin 动态链接元数据（§2.19）；fat 输出空数组。非 macho 忽略。可单独使用 |
| `--pe-links` | 对判定为 `pe` 的文件，列出 delay-load DLL 与导出摘要和名称（§2.20）。非 pe 忽略。可单用或与 `--pe` 同用 |
| `--hex N` | 预览偏移 0 起、已经读入的原始前缀，N 为十进制整数 1–4096（§2.18）。缺值、重复、非法或越界在 I/O 前退出码 **2**。不改变 `bytes_read` |
| `-h, --help` / `-V, --version` | 帮助 / 版本。版本输出 `headx 0.16.1` |
| `completion bash\|zsh\|pwsh` | 向 stdout 输出静态补全脚本。恰好一个 shell 名。不接受 `--json` 与数据选项 |
| `man` | 向 stdout 输出 roff 手册页。不接受额外参数、`--json` 与数据选项 |

**不提供 `--dry-run`**：headx 是只读工具，无任何修改系统状态的操作，故 `--dry-run` 无意义、不实现。

**`--hex` 不是 hexdump**：只预览已经读入的原始前缀（§2.18）。不提供偏移选择、ASCII 栏、反向转换或 `--bytes`。内部读取窗口 64 KiB 仍是实现细节，不是用户可调的读取上限。

### 2.2 参数

- `<path>...`：一个或多个文件路径。Windows 同时接受 `/` 与 `\`。
- 零个路径 → 用法错误，退出码 **2**（**不**隐式读 stdin，避免 Windows 上误卡住；stdin 必须显式 `-`）。
- `-`：从 stdin 读前缀窗口（至多 64 KiB）。`size` 与 `modified` 为 `null`；已读 0 字节时 `kind` 仍为 `empty`，不得把未知大小写成 0。stdin 不可 seek：若 `MZ` 的 `e_lfanew` 超出已读窗口，不报 `pe`，回落后续规则（通常 `unknown`）。Mach-O 只看已读前缀（thin 4 字节魔数即可；fat 需 8 字节且 `nfat_arch` 在 0–32）。WASM 只看已读前缀（必须凑齐 8 字节：`\0asm` + LE version）。WebP 只看已读前缀（必须凑齐 12 字节：`RIFF` + 尺寸 + `WEBP`；宽高仅当前缀内有完整可解析的 VP8 / VP8L / VP8X）。BMP 必须凑齐 26 字节并满足 DIB 长度白名单；TIFF/BigTIFF 必须凑齐四字节签名。`--entries` 仅当 EOCD 落在已读前缀内才列出（空归档或整包小于 64 KiB）；否则 `entries` 为空数组，kind 仍为 `zip`，退出码 0。`--chunks` 仅列出前缀内完整 chunk；超出前缀的后续 chunk 不列入，kind 仍为 `png`，退出码 0。`--pe` 仅解析前缀内完整节表与导入描述符；否则已读到的列入、缺则空数组，kind 仍为 `pe`，退出码 0。`--sections` 仅收录前缀内完整的 WASM section（id、LEB128 与 payload 都落在已读字节内）；未完成的下一项不列入，已收集项保留，kind 仍为 `wasm`，退出码 0。`--custom-names` 只在这些完整节的 payload 内读名称，不为名称继续读 stdin。`--load-commands` 仅收录前缀内完整的 thin load command（8 字节命令头与整个 cmdsize 范围都落在已读字节内），不为补齐而继续读 stdin；未完成的下一项不列入，kind 仍为 `macho`，退出码 0。stdin 内容不是 PE 且传了 `--pe` → 退出码 **3**。
- 路径是目录（含目录符号链接 / junction）→ 该条目 `error.code="is_directory"`，退出码 **3**。
- 直接路径必须是普通文件。FIFO、socket、字符设备、块设备以及其它 `is_regular_file` 为假的节点 → `error.code="invalid_input"`，退出码 **3**，预检发现异常时不打开。预检通过后仍核对实际打开的句柄，只读普通文件。`file_size` 失败不得继续打开。
- 文件符号链接：目标是普通文件时跟随并识别目标内容。目标不存在 → 该条目 **4**。目标是目录 → `is_directory` / **3**。目标不是普通文件 → `invalid_input` / **3**，不打开。跟随目标同样用 `status` / `is_regular_file` 确认。
- 显式 `-` 不走路径类型检查。stdin 可以是管道，仍只读前缀窗口。
- 多路径：**不 fail-fast**，逐个处理，最终退出码取各条目中的**最大**值。

### 2.3 识别顺序与 kind

对每个成功打开的文件，先取前缀（默认至多 64 KiB）。**PE 额外按 `e_lfanew` seek**（不把整个文件读进内存）。v0.7.1：该偏移在 seek 之前必须能装入 `std::streamoff`，并且小于文件大小（调用方未给出大小时先 seek 到末尾测量）。通过校验的远偏移只再读至多 94 字节 PE 头；**不得**按 `e_lfanew` 分配包含中间空洞的缓冲区。校验失败则不 seek、不按偏移分配，只用已读前缀继续识别。识别按下列顺序，命中即停：

| 顺序 | `kind` | 判定 | 抽出的字段 |
|------|--------|------|-----------------|
| 1 | `empty` | 普通文件大小为 0，或 stdin 已读 0 字节 | 无。文件 `size=0`；stdin 的 `size` 与 `modified` 仍为 null |
| 2 | `pe` | `MZ` 且 `e_lfanew` 处为 `PE\0\0` | `machine` · `pe_format`（`pe32` / `pe32+`）· `subsystem`（读得到则为整数，否则 `null`）。`--pe` 另见 §2.9 |
| 3 | `elf` | `7F 45 4C 46` | `elf_class`（`32` / `64`）· `endian`（`le` / `be`）· `type` · `machine` |
| 4 | `macho` | 见下：thin / fat 魔数（含字节序变体） | thin：`cpu` · `filetype`（头不足 16 字节则为 `null`）。fat：`nfat_arch`。公共：`fat` · `bits` · `endian`。`--load-commands` 另见 §2.16 |
| 5 | `wasm` | `\0asm`（`00 61 73 6d`）且其后 4 字节 little-endian version（共 8 字节） | `version`（无符号整数）。`--sections` 另见 §2.15 |
| 6 | `png` | 8 字节 PNG 签名 | `width` · `height` · `bit_depth` · `color_type`（来自 IHDR；IHDR 不完整则这些为 `null`）。`--chunks` 另见 §2.8 |
| 7 | `jpeg` | `FF D8 FF` | `width` / `height`（前缀窗口内找到 SOF 才有，否则 `null`） |
| 8 | `gif` | `GIF87a` / `GIF89a` | `version` · `width` · `height` |
| 9 | `webp` | 12 字节：`RIFF` + 4 字节 LE 尺寸（不校验文件总长）+ `WEBP` | `width` · `height`（来自第一个可解析的 VP8 / VP8L / VP8X；读不出则为 `null`） |
| 10 | `bmp` | `BM`；offset 14 的 LE DIB 长度属于 12 / 40 / 52 / 56 / 108 / 124；前缀至少 26 字节 | `width` · `height` · `bits_per_pixel`；见 §2.13 |
| 11 | `tiff` | classic：`II 2A 00` / `MM 00 2A`；BigTIFF：`II 2B 00` / `MM 00 2B` | `byte_order`（`little` / `big`）· `bigtiff`；见 §2.14 |
| 12 | `zip` | `PK\x03\x04` / `PK\x05\x06` / `PK\x07\x08` | `local`（是否为本地文件头 `PK\x03\x04`）。`--entries` 另见 §2.7 |
| 13 | `pdf` | 以 `%PDF-` 开头 | `pdf_version`（`%PDF-` 后至空白或 8 字符） |
| 14 | `json` | 可选 UTF-8 BOM + 空白后首字节为 `{` 或 `[` | `top_level`（`object` / `array`）。**不**做完整 JSON 解析或合法性校验 |
| 15 | `text` | UTF-8/UTF-16 BOM，或无 NUL 且可视为 UTF-8 文本（允许 `\t` `\n` `\r`） | `encoding`（`utf-8` / `utf-8-bom` / `utf-16le` / `utf-16be`）· `preview`（首行截断至 80 字符） |
| 16 | `unknown` | 其余 | 仅 `magic`（前至多 8 字节） |

Mach-O 魔数写死文件内前 4 字节（含字节序变体）：

| 形态 | 文件内字节 | 常量 |
|------|------------|------|
| thin 32 LE | `CE FA ED FE` | MH_MAGIC `0xFEEDFACE` |
| thin 32 BE | `FE ED FA CE` | MH_CIGAM |
| thin 64 LE | `CF FA ED FE` | MH_MAGIC_64 `0xFEEDFACF` |
| thin 64 BE | `FE ED FA CF` | MH_CIGAM_64 |
| fat 32 BE | `CA FE BA BE` | FAT_MAGIC `0xCAFEBABE` |
| fat 32 LE | `BE BA FE CA` | FAT_CIGAM |
| fat 64 BE | `CA FE BA BF` | FAT_MAGIC_64 |
| fat 64 LE | `BF BA FE CA` | FAT_CIGAM_64 |

thin：4 字节魔数即可报 `macho`；头不足 16 字节时 `cpu` / `filetype` 为 `null`。fat：必须读到 8 字节；`nfat_arch` 按该魔数的字节序取 u32，仅当 **0–32（含）** 才报 `macho`，否则不命中、继续后续规则（避免把 Java class 的 `CAFEBABE` 误判为 fat；典型 Java major≥45）。缺省不解析 load command；`--load-commands` 的扫描规则见 §2.16。不解码 fat 里每一 slice。

WASM：文件内前 4 字节必须为 `\0asm`（`00 61 73 6d`），随后 4 字节按 **little-endian** 读 u32 为 `version`。必须凑齐 **8 字节** 才报 `wasm`；不足则不命中、继续后续规则。缺省不解析 section。`version` 原样给出（常见为 1，其它整数值仍报 `wasm`）。`--sections` 的扫描规则见 §2.15，`--custom-names` 见 §2.17。

WebP：文件内前 4 字节必须为 `RIFF`，offset 8 起 4 字节必须为 `WEBP`（共 **12 字节**）。offset 4 的 LE u32 是 RIFF 尺寸字段，**不**与文件总长核对。不足 12 字节或 offset 8 不是 `WEBP`（如 `WAVE`）则不命中、继续后续规则（`RIFF` 可能落到 `text`）。宽高仅从已读前缀内完整 chunk 解析，见 §2.12。

BMP：前两字节必须为 `BM`，offset 14 的 DIB header size 按 LE u32 读取且只能是 12 / 40 / 52 / 56 / 108 / 124，并且前缀至少 **26 字节**才命中。DIB 长度不在白名单或字段截断时不报 `bmp`。字段规则见 §2.13。

TIFF：只看前四字节。`49 49 2a 00` / `4d 4d 00 2a` 为 classic TIFF；`49 49 2b 00` / `4d 4d 00 2b` 为 BigTIFF。其它 `II` / `MM` 前缀不命中。字段规则见 §2.14。

`magic` 一律为前缀前至多 8 字节的小写 hex。人类轨带空格（`4d 5a`），JSON 不带空格（`4d5a`）。空文件 `magic` 为空字符串。

`MZ` 但无法读到合法 `PE\0\0`：不报 `pe`，继续后续规则（通常 `unknown`）。对此类路径传 `--pe` → 退出码 **3**。

### 2.4 人类轨

默认键值块，字段顺序固定。多文件之间空一行。未知 kind 的类型专有行省略。

```
Path:       samples/fixtures/tree/docs/README.md
Kind:       text
Size:       123 B
Modified:   2026-09-16T00:00:00Z
Magic:      23 20
Encoding:   utf-8
Preview:    # title
```

规则：

- `Size`：人类可读 1024 进制（`B` / `KiB` / `MiB` / `GiB`），stdin 打印 `Size:       -`。
- `Modified`：UTC ISO-8601 秒精度（`Z` 后缀）；stdin 打印 `-`。
- `-q`：只打印 `kind`，一行一个，无键名。
- `-v`：stderr 追加 `bytes_read=<n> path=<path>`；`-vv` 再追加 `kind=<kind>`。
- 失败条目：不写 stdout 键值块（`-q` 也不打 kind）；错误写 stderr。JSON 轨仍在 `files[]` 保留该条目。
- zip 默认（无 `--entries`）：在 Magic 之后打印 `Local:      true|false`。
- zip 且 `--entries`：再打印 `Entries:    <n>`，随后每个中央目录文件名独占一行、前缀两个空格（空归档则只有计数行）。指定 `--diagnose` 时，计数前另有一行 `ZIP` 说明本次目录观察的状态和依据。
- png 且 `--chunks`：在宽高行之后打印 `Chunks:     <n>`，随后每个 chunk 独占一行、前缀两个空格，格式 `TYPE length`（IHDR-only 则只有计数行 `Chunks:     0`）。
- pe 且 `--pe`：在 Machine/Format/Subsystem 之后打印 `Sections:   <n>`，随后每节独占一行、前缀两个空格，格式 `name virtual_size raw_size`；再打印 `Imports:    <n>`，随后每个 DLL 名独占一行、前缀两个空格（无节/无导入则只有对应计数行）。
- macho thin：在 Magic 之后打印 `Bits`（`32` / `64`）、`Endian`（`le` / `be`）、`Cpu`、`Filetype`（头不足则省略 Cpu/Filetype）。
- macho fat：在 Magic 之后打印 `Fat:        true`、`Endian`、`Arches:     <n>`（即 `nfat_arch`）。
- macho 且 `--load-commands`：在上述行之后打印 `Load cmds:  <n>`，随后每项独占一行、前缀两个空格，格式 `cmd offset size`（十进制；fat 与空数组只有计数行 `Load cmds:  0`）。
- macho 且 `--macho-links`：再打印 `Links:      <n>`。每项一行、前缀两个空格：`kind cmd offset size name timestamp current compatibility`。`name` 成功时为双引号转义字符串，失败为无引号 `null`。`timestamp` 为十进制原值或 `null`。两个版本在人类轨格式化为 `X.Y.Z`（`X = value >> 16`，`Y = (value >> 8) & 0xff`，`Z = value & 0xff`），JSON 仍是原始 uint32。rpath 这三个字段为 `null`。fat 与空数组只有 `Links:      0`。
- wasm：在 Magic 之后打印 `Version:    <n>`（即 `wasm.version`）。`--sections` 时再打印 `Sections:   <n>`，随后每项独占一行、前缀两个空格，格式 `id offset size`（十进制；空数组只有计数行）。`--custom-names` 时，仅自定义节在该行末尾追加名称：成功为双引号转义字符串，失败为无引号的 `null`；非自定义节不加第四字段。转义规则见 §2.17。
- webp：能读出宽高时在 Magic 之后打印 `Width` / `Height`（对齐 jpeg）；读不出则省略这两行，Kind 仍为 `webp`。
- bmp：字段非 null 时在 Magic 之后依次打印 `Width` / `Height` / `Bits/pixel`。
- tiff：在 Magic 之后打印 `Byte order: little|big` 与 `BigTIFF:   true|false`。
- `--hex`：在上述字段之后打印 `Hex:`。随后每行两个空格加至多 16 字节的小写连续 hex（无空格、无偏移、无 ASCII 栏）。末行可以短于 16 字节。已读前缀为空时只有 `Hex:`。`-q` 不打印该段。同时给出 `--json` 时只输出 JSON，不另写人类轨。

### 2.5 stdin

| 场景 | 当前读取行为 |
|------|------|
| `headx -` | ✅ 嗅探 stdin 前缀（至多 64 KiB）；Mach-O / WASM / WebP / BMP / TIFF 使用与文件相同的前缀规则 |
| `headx --entries -` | ✅ kind 仍按前缀判定；仅当前缀内含完整 EOCD 时列出文件名，否则 `entries=[]` |
| `headx --chunks -` | ✅ kind 仍按前缀判定；仅列出前缀内完整 chunk，否则已读到的列入、缺则 `chunks=[]` |
| `headx --sections -` | ✅ kind 仍按前缀判定；仅收录前缀内完整的 WASM section，否则已读到的列入、缺则 `sections=[]`。非 wasm 忽略 |
| `headx --sections --custom-names -` | ✅ 与 `--sections -` 相同的前缀边界；完整自定义节才读取其 payload 内的名称。非 wasm 忽略，不新增字段。单独 `--custom-names` 在读取前退出码 2 |
| `headx --load-commands -` | ✅ kind 仍按前缀判定；仅收录前缀内完整的 thin load command，不继续读 stdin；fat 为 `load_commands=[]`。非 macho 忽略 |
| `headx --pe-links -` | ✅ 只用已有 64 KiB 前缀；目录、名称表及名称在前缀内有界读取，无法取得的字段为 null，不追加读取（§2.20） |
| `headx --macho-links -` | ✅ 与 `--load-commands -` 同一前缀边界。完整落入前缀的链接命令才列入；名称只在这些字节里找，找不到则为 `null`，不继续读 stdin。fat 为 `links=[]` |
| `headx --pe -` | ✅ 若前缀判定为 pe：仅解析前缀内完整节表/导入描述符；否则已读到的列入、缺则空数组。若不是 pe（含 macho / wasm / webp）→ 退出码 3 |
| `headx --hex N -` | ✅ 只编码已经读入的前缀，不把 stdin 读到 EOF，也不为凑满 N 再读。短于 N 则只输出已有字节。非法 N 在读取前退出码 2 |
| `headx --files0-from -` | 读取 NUL 终止的 UTF-8 路径，整单验证通过后逐项识别。见 v0.16.1 的清单上限。 |
| 目录 | ❌ 拒绝（退出码 3） |

空 stdin（显式 `-` 且立即 EOF）成功退出：`kind=empty`，`size` / `modified` 为 null。带 `--hex` 时原始前缀为 `""`。零个路径即使 stdin 有数据也是用法错误 2，不把它识别成 empty。

只有 `--files0-from -` 从标准输入读路径。位置参数 `-` 仍然读取文件内容。多文件 JSON 只返回一个对象。

### 2.6 示例即契约（`--help` 内嵌，每条都有对应测试）

本节补充命令回归实例。根帮助的日常示例用自备 `demo.zip` 等文件单独验收。以下路径使用仓库夹具 `samples/fixtures/tree`（`samples/generate.ps1` 幂等生成）。二进制 zip / png / pe / macho / wasm / webp / bmp / tiff 用测试 / smoke 临时文件或构建出的 `headx.exe` 覆盖，不改 `samples/generate.ps1`。

示例 1 — 文本文件：

```bash
headx samples/fixtures/tree/docs/README.md
# → stdout: Kind: text（及 Path/Size/Modified/Magic/Encoding/Preview）
# → 退出码 0
```

示例 2 — JSON 机器轨：

```bash
headx --json samples/fixtures/tree/src/main.cpp
# → stdout: 单个 JSON envelope（§4.1），result.files[0].kind 为 text，ok 为 true
# → 退出码 0
```

示例 3 — `--entries` 用于非 zip（忽略该 flag）：

```bash
headx --entries samples/fixtures/tree/docs/README.md
# → stdout: 与不加 --entries 相同（Kind: text）；不出现 Entries 行
# → 退出码 0
```

示例 4 — `--chunks` 用于非 png（忽略该 flag）：

```bash
headx --chunks samples/fixtures/tree/docs/README.md
# → stdout: 与不加 --chunks 相同（Kind: text）；不出现 Chunks 行
# → 退出码 0
```

示例 5 — `--pe` 用于非 PE（退出码 3，不忽略）：

```bash
headx --pe samples/fixtures/tree/docs/README.md
# → stdout 空（人类轨不写键值块）；stderr 提示不是 PE
# → 退出码 3
```

PE 成功路径（节表非空、导入 DLL 名）用构建出的 `headx` 可执行文件与合成夹具覆盖，不把不稳定的构建路径写进 `--help`。Mach-O、WASM、WebP、BMP、TIFF 成功路径均用合成字节与临时文件覆盖，不把临时路径写进 `--help`。WASM `--sections` 与 `--custom-names` 的成功路径同样用合成字节覆盖。Mach-O `--load-commands` 与 `--macho-links` 的成功路径只用合成字节覆盖，不读取本机真实 Mach-O，也不执行这些字节。

示例 6 — `--sections` 用于非 wasm（忽略该 flag）：

```bash
headx --sections samples/fixtures/tree/docs/README.md
# → stdout: 与不加 --sections 相同（Kind: text）；不出现 Sections 行
# → 退出码 0
```

示例 7 — `--load-commands` 用于非 Mach-O（忽略该 flag）：

```bash
headx --load-commands samples/fixtures/tree/docs/README.md
# → stdout: 与不加 --load-commands 相同（Kind: text）；不出现 Load cmds 行
# → 退出码 0
```

示例 7b — `--macho-links` 用于非 Mach-O（忽略该 flag）：

```bash
headx --macho-links samples/fixtures/tree/docs/README.md
# → stdout: 与不加 --macho-links 相同（Kind: text）；不出现 Links 行
# → 退出码 0
```

示例 7c — 工件命令：

```bash
headx completion bash
headx man
# → stdout: 静态补全脚本或 roff，以 LF 结尾，无 CR、无 BOM
# → 退出码 0
```

示例 8 — `--sections --custom-names` 用于非 wasm（忽略这两个 flag）：

```bash
headx --sections --custom-names samples/fixtures/tree/docs/README.md
# → stdout: 与不加这两个 flag 相同（Kind: text）；不出现 Sections 行，也不出现名称
# → 退出码 0
```

示例 9 — `--hex` 预览文本前缀：

```bash
headx --hex 16 samples/fixtures/tree/docs/README.md
# → stdout: Kind: text，并在既有字段之后有 Hex 段；首行恰好 16 字节的小写连续 hex（文件更短则更短）
# → 退出码 0
```

### 2.7 `--entries`（v0.2，本版保留）

仅当该路径已被 §2.3 判定为 `zip` 时生效。只读中央目录，**不解压、不写临时文件、不跟随数据描述符去拼内容**。

规则：

- 可 seek 文件：从文件末尾向前定位 EOCD（`PK\x05\x06`，含至多 65535 字节注释）。若 EOCD 中的条目数/偏移为 ZIP64 哨兵（`0xFFFF` / `0xFFFFFFFF`），再读 ZIP64 EOCD locator（`PK\x06\x07`）与 ZIP64 EOCD（`PK\x06\x06`）取 64 位偏移与计数。然后 seek 到中央目录，按 `PK\x01\x02` 逐条取文件名。
- 多卷/分盘（EOCD 盘号非 0）→ `entries=[]`，kind 仍为 `zip`，退出码 0。
- 中央目录缺失或损坏 → `entries` 为空或只含已读出的完整项，kind 仍为 `zip`，退出码 0（嗅探已成功；不把坏归档升格为失败）。
- 目录条目按中央目录原样保留（通常以 `/` 结尾）。
- 文件名：通用标志 bit 11 置位则按严格 UTF-8 读取，编码有误时停止并报告记录损坏。未置位时若字节为合法 UTF-8 则原样保留，否则按 Latin-1 映射到 UTF-8。不转义、不改分隔符。
- 上限：中央目录至多读 **16 MiB**、至多列出 **100000** 条（超出则截断已读部分，不失败）。
- 非 zip：忽略 `--entries`（示例 3）。
- 不加 `--entries`：JSON `zip` 对象**不**出现 `entries` 键（与 v0.1.1 形状兼容）。
- 加 `--entries` 且为 zip：`zip.entries` 恒为字符串数组（可空）。
- 不列出压缩方法、CRC、未压缩大小、注释、extra field。

#### 可选的目录诊断

仅 `--entries --diagnose` 的 ZIP 文件报告增加 `zip.diagnostic`，内含 `status`、`reason`。仅 `limited` 增加整数 `limit`。普通文本给出相同结论、中文原因和适用的上限。空数组本身不能证明归档为空。

| status | reason | 可确认的范围 |
|---|---|---|
| `complete` | `directory_read` | 目录记录读完，数量与声明相符。 |
| `empty` | `empty_directory` | 单卷结束记录、目录起点、长度和计数一致地表明目录为空。 |
| `invalid` | `directory_bounds`、`entry_record`、`entry_count`、`zip64_record` | 已读结构存在矛盾，分别对应目录边界、记录、数量或 ZIP64 元数据。 |
| `incomplete` | `end_not_found`、`short_read` | 在可用字节里找不到完整结束记录，或按偏移读取未完成。不能据此确定原文件损坏。 |
| `unsupported` | `multi_disk`、`directory_extension` | 跨卷或遇到不解析的目录扩展。 |
| `limited` | `prefix_limit`、`directory_limit`、`entry_limit` | 标准输入读满 65536 字节仍未定位结束记录、达到目录 16777216 字节上限或达到 100000 项上限。 |

标准输入只判断前缀内能否读完目录，不再取下一字节探测 EOF。可定位文件按尾部记录查找目录，偏移、长度和全卷声明必须一致。只处理普通单卷目录和基础 ZIP64 元数据。仅达到条目数或目录字节数上限且尚有剩余记录时才报告对应的上限。遇到不完整记录时保留此前已列出的名称。

### 2.8 `--chunks`（v0.3，本版保留）

仅当该路径已被 §2.3 判定为 `png` 时生效。只读 chunk 头，**不校验 CRC、不解码 payload、不写临时文件**。

规则：

- PNG 布局：8 字节签名 + 若干 chunk。每个 chunk 为 `length`（4 字节大端，data 字节数）+ `type`（4 字节）+ data（`length` 字节）+ CRC（4 字节）。
- 从签名之后开始遍历。**第一个 chunk 若类型为 IHDR 则不列入**；其后每个**完整** chunk 列入（含 `IDAT` 与 `IEND`）。若第一个 chunk 不是 IHDR，则从第一个起列入（损坏文件仍尽量列出）。
- `type` 为四字节原样（通常 ASCII 字母）；`length` 为 PNG 长度字段（不含 type / CRC）。
- 遇到 `IEND`：列入后停止（其后数据忽略）。
- 可 seek 文件：读 8 字节（length+type）后 skip `length+4`（data+CRC），不把 payload 读进内存。
- stdin / 不可 seek：只解析已读 64 KiB 前缀里的完整 chunk。
- 截断、损坏、length 超出剩余字节、无完整 IHDR：已列出的保留，缺则 `chunks=[]`，kind 仍为 `png`，退出码 0（嗅探已成功；不把坏图升格为失败）。
- 上限：至多列出 **100000** 条（超出则截断已读部分，不失败）。
- 非 png：忽略 `--chunks`（示例 4）。
- 不加 `--chunks`：JSON `png` 对象**不**出现 `chunks` 键（与 v0.2 形状兼容）。
- 加 `--chunks` 且为 png：`png.chunks` 恒为对象数组（可空）。每项 `{ "type": "IDAT", "length": 12 }`。
- 不列出 CRC、不解码 tEXt / iTXt / zTXt、不合并多段 IDAT、不校验 IHDR 字段合法性。

### 2.9 `--pe`（v0.4，本版保留）

仅当该路径已被 §2.3 判定为 `pe` 时列出深字段。只读节表与导入目录，**不解析每个导入符号、不读 bound import、不写临时文件、不把节 raw 读进内存**。`--pe` 本身仍不读 delay-load / 导出表；opt-in 对应能力见 §2.20。

规则：

- 从 `e_lfanew` 处的 `PE\0\0` 之后读 COFF：`NumberOfSections`、`SizeOfOptionalHeader`。节表紧跟 Optional Header，每项 40 字节。
- 每节：`name` 为 COFF 8 字节名、去掉尾部 NUL（不足 8 字节则原样；`/nn` 字符串表名**不**解析）；`virtual_size` 为 `Misc.VirtualSize`；`raw_size` 为 `SizeOfRawData`。顺序与节表一致。
- 导入：仅 `IMAGE_DIRECTORY_ENTRY_IMPORT`（DataDirectory[1]）。按 Optional Magic 区分 PE32（`0x10b`，目录始于可选头偏移 96）与 PE32+（`0x20b`，始于 112）。RVA 经节表映射到文件偏移；逐条读 20 字节 `IMAGE_IMPORT_DESCRIPTOR` 直至全零项。只取 `Name` RVA 指向的 ASCIIZ DLL 名（原样大小写）。**不**解析 OriginalFirstThunk / FirstThunk。
- RVA 区间（v0.7.1）：`span = max(VirtualSize, SizeOfRawData)`，命中条件为 `rva >= VirtualAddress && rva - VirtualAddress < span`，两端都用 64 位。`VirtualAddress + span` 不得在 `uint32` 上回绕后再比较；回绕后落到低地址的 RVA 不算命中。文件偏移为 `PointerToRawData + (rva - VirtualAddress)`，同样用 64 位。
- 可 seek 文件：按偏移读 COFF / 节表 / 导入描述符 / DLL 名，不读节 raw 内容。不加 `--pe` 时**不**为深字段额外 seek（大 `e_lfanew` 的 `bytes_read=65536+94` 与 v0.1.1 一致）。
- stdin / 不可 seek：只解析已读 64 KiB 前缀里的完整节表项与完整导入描述符。
- 截断、损坏、RVA 无法映射、无导入目录、`NumberOfRvaAndSizes < 2`：已列出的保留，缺则 `sections=[]` 和/或 `imports=[]`，kind 仍为 `pe`，退出码 0（嗅探已成功；不把坏 PE 升格为失败）。
- 上限：节至多 **1024** 条、导入 DLL 至多 **100000** 条（超出则截断已读部分，不失败）。
- 非 pe（该条目嗅探已成功）：**不忽略**。该条目 `ok=false`，退出码 **3**，`error.code="invalid_input"`，`kind=null`；人类轨不写键值块，错误写 stderr（示例 5）。已有失败码不改写：不存在仍 4、无权限仍 5。
- 多文件：取各条目退出码最大值。成功 PE + 非 PE → 最终 **3**，顶层 `error.code="partial_failure"`。
- 不加 `--pe`：JSON `pe` 对象**不**出现 `sections` / `imports` 键（与 v0.3 形状兼容）。
- 加 `--pe` 且为 pe：`pe.sections` 恒为对象数组（可空），`pe.imports` 恒为字符串数组（可空）。
- 不列出节 Characteristics、VirtualAddress、PointerToRawData、重定位、TLS；`--pe` 本身仍不列导出表与 delay-load，见 §2.20。

### 2.10 Mach-O（v0.5，本版保留；load command 索引见 §2.16）

缺省嗅探只读魔数与少量固定偏移字段。`--load-commands` 才扫描 thin load command 头。

规则：

- thin：`mach_header` / `mach_header_64` 的 `cputype`（偏移 4，u32）与 `filetype`（偏移 12，u32），按魔数字节序读取。
- `cpu` 映射：`i386`(7)、`x86_64`(0x01000007)、`arm`(12)、`arm64`(0x0100000c)、`ppc`(18)、`ppc64`(0x01000012)；其余 `0x........`（8 位小写 hex）。
- `filetype` 映射：`object`(1)、`execute`(2)、`fvmlib`(3)、`core`(4)、`preload`(5)、`dylib`(6)、`dylinker`(7)、`bundle`(8)、`dylib_stub`(9)、`dsym`(10)、`kext`(11)、`fileset`(12)；其余 `0x........`。
- fat：只读 `nfat_arch`（偏移 4，u32），不遍历 `fat_arch` / `fat_arch_64`，不打开各 slice。
- 不加 `--load-commands` 时不索引 load command 头。不加 `--macho-links` 时不读 dylib / rpath 名称。任何情况下都不解析符号表、uuid，不展开 `@rpath`，不进入 fat slice。
- 对 macho 文件传 `--pe` → 该条目退出码 **3**（与其它非 PE 相同），即使同时传了 `--load-commands`。

### 2.11 WASM（v0.6，本版保留；section 索引见 §2.15）

缺省嗅探只读 8 字节魔数与 version。`--sections` 才扫描 section 头。

规则：

- 前 4 字节必须为 `\0asm`（`00 61 73 6d`）。
- 随后 4 字节按 little-endian 读 u32，写入 `wasm.version`。
- 必须凑齐 8 字节才报 `kind=wasm`；不足则不命中。
- 不加 `--sections` 时不解析 section 头、不读 name 自定义段、不枚举 export / function。
- 对 wasm 文件传 `--pe` → 该条目退出码 **3**（与其它非 PE 相同），即使同时传了 `--sections`。

### 2.12 WebP（v0.7，本版保留）

缺省嗅探即可，**不加新 flag**。只读 `RIFF....WEBP` 与少量 chunk 头字段。

规则：

- 前 4 字节必须为 `RIFF`，offset 8 起 4 字节必须为 `WEBP`。必须凑齐 **12 字节** 才报 `kind=webp`；不足则不命中。
- offset 4 的 4 字节 little-endian 是 RIFF 尺寸（文件总长减 8），**不**与实际文件大小核对。
- 从 offset 12 起按 RIFF chunk 扫描已读前缀：FourCC（4 字节）+ size（LE u32）+ payload（size 字节）；size 为奇数时其后有 1 字节 padding。超出前缀或 size 越界则停止。
- **第一个**能解析出宽高的 `VP8X` / `VP8 `（含尾部空格）/ `VP8L` 写入 `webp.width` / `webp.height`（整数像素）。读不出则两字段为 `null`，kind 仍为 `webp`，退出码 0。
  - `VP8X`：payload 至少 10 字节；offset 4–6 为 24-bit LE canvas width minus one，offset 7–9 为 24-bit LE canvas height minus one；各加 1。
  - `VP8 `：payload 至少 10 字节；首字节 bit0=0（keyframe），随后 start code `9d 01 2a`，再 16-bit LE 宽/高，各取低 14 位（`& 0x3fff`）。
  - `VP8L`：payload 至少 5 字节；首字节签名 `0x2f`，随后 32-bit LE：低 14 位为 width minus one，接着 14 位为 height minus one；各加 1。
- 不解码像素、不列 ANMF 动画帧、不读 ICCP / EXIF / XMP、不校验 RIFF 尺寸或 chunk CRC。
- 对 webp 文件传 `--pe` → 该条目退出码 **3**（与其它非 PE 相同）。

### 2.13 BMP（v0.8，本版保留）

缺省嗅探即可，**不加新 flag**。只读 BMP 文件头后的 DIB 固定字段。

规则：

- 前两字节必须为 ASCII `BM`。
- offset 14 的 DIB header size 按 little-endian u32 读取，只接受 **12 / 40 / 52 / 56 / 108 / 124**。
- 必须至少读到 **26 字节**才报 `kind=bmp`；签名、DIB 长度或最小前缀任一不满足都继续后续规则。
- DIB size=12（BITMAPCOREHEADER）：offset 18 / 20 的宽高按 little-endian uint16 读取；offset 24 的 `bits_per_pixel` 按 little-endian uint16 读取。
- 其余受支持 DIB：offset 18 / 22 的宽高按 little-endian int32 读取；高度输出绝对值。`INT32_MIN` 必须先扩展到安全的宽整数再取绝对值，结果为 `2147483648`，不得有有符号溢出；offset 28 的 `bits_per_pixel` 按 little-endian uint16 读取。
- 任何字段若实际前缀不足则为 `null`，不得越界读取；例如 26–29 字节的非 CORE BMP 仍识别为 `bmp`，但 `bits_per_pixel` 为 `null`。
- 不校验文件总长、像素数组偏移、planes、compression 或颜色表；不解码像素。
- 对 bmp 文件传 `--pe` → 该条目退出码 **3**（与其它非 PE 相同）。

### 2.14 TIFF / BigTIFF（v0.8，本版保留）

缺省嗅探即可，**不加新 flag**。只读四字节签名。

规则：

- `49 49 2a 00` → `byte_order=little`、`bigtiff=false`。
- `4d 4d 00 2a` → `byte_order=big`、`bigtiff=false`。
- `49 49 2b 00` → `byte_order=little`、`bigtiff=true`。
- `4d 4d 00 2b` → `byte_order=big`、`bigtiff=true`。
- 不足 4 字节或版本字不匹配时不报 `tiff`。
- 不读取 offset size/reserved 字段，不遍历 IFD，不解析 tag，不解码 strip/tile/像素。
- 对 tiff 文件传 `--pe` → 该条目退出码 **3**（与其它非 PE 相同）。

### 2.15 `--sections`（v0.9，本版保留）

仅当该路径已被 §2.3 判定为 `wasm` 时生效。只记录 section 头，**不解析 payload、不枚举 export / function / code、不校验 section 顺序或模块合法性**。不传 `--custom-names` 时不读自定义节名称；名称规则见 §2.17。

规则：

- 非 wasm：忽略 `--sections`（示例 6）。输出与不加该 flag 相同，不出现 `Sections` 行，JSON 不出现 `sections` 键。
- 不加 `--sections`：JSON `wasm` 仍只有 `version`，不出现 `sections` 键。人类轨仍只有 `Version`。
- 加 `--sections` 且为 wasm：`wasm.sections` 恒为数组（可空）。每项为：

```json
{ "id": 1, "offset": 8, "size": 4 }
```

  - `id`：section id 字节的无符号值（0–255）。不传 `--custom-names` 时，`id=0` 的自定义段也只记录这个数，不解析名字。
  - `offset`：该 id 字节距文件起点的偏移。
  - `size`：紧随其后的 u32 LEB128 所声明的 payload 字节数，不含 id 字节和 LEB128 自身。
- 仅 `version=1` 从偏移 8 起顺序扫描。其它 version（含 0）输出空数组，不扫描后续字节。kind 仍为 `wasm`，退出码 0。
- 长度是最多 5 字节的无符号 LEB128，解码为 u32。第五字节的高 4 位必须为 0，否则视为坏长度并停止。不要求最短编码。不接受第 6 字节。
- 每一步用无回绕的加法检查偏移，并用剩余长度检查 payload 终点。可 seek 文件的范围是文件大小；stdin 的范围是已读前缀。
- 可 seek 文件在确认 payload 不越界后跳过 payload，不按声明长度分配内存，也不把 payload 读入缓冲区。`bytes_read` 只增加实际再读到的 id 与 LEB128 字节，不含被跳过的 payload。`--custom-names` 实际读到的名称字节另计，见 §2.17。
- stdin 不可 seek：只收录已读 64 KiB 前缀内完整的 section（id、LEB128 与 payload 都在前缀内）。跨出前缀的项不列入。
- 截断（LEB128 未写完，或 payload 超出已知范围）、坏长度、越界：停止，保留已收集项，不列入未完成的那一项。kind 仍为 `wasm`，退出码 **0**。
- 最多 100000 项。达到上限后停止，保留这 100000 项，退出码 0。
- `-q` 仍只输出 kind。
- 与 `--entries` / `--chunks` 互不排斥。`--pe` 的「非 PE → 退出码 3」优先：对 wasm 传 `--pe` 仍是 `invalid_input` / **3**，不输出 section 列表。

人类轨与 JSON 共用同一 `wasm.sections`。空数组也输出：人类轨为 `Sections:   0`，JSON 为 `"sections": []`。

### 2.16 `--load-commands`（v0.10，本版新增）

仅当该路径已被 §2.3 判定为 `macho` 时生效。只记录 thin load command 的 8 字节命令头，**不解析 segment / section 内容、符号表、rpath、dylib 名，不进入 fat slice，不反汇编，不执行输入文件，不做完整 Mach-O 格式校验**。

规则：

- 非 macho：忽略 `--load-commands`（示例 7）。输出与不加该 flag 相同，不出现 `Load cmds` 行，JSON `macho` 仍为 `null`。
- 不加 `--load-commands`：JSON `macho` 不出现 `load_commands` 键，人类轨不出现 `Load cmds` 行。
- 加 `--load-commands` 且为 macho：`macho.load_commands` 恒为数组（可空）。fat Mach-O 恒为 `[]`，不进入任何 slice。thin 每项为：

```json
{ "cmd": 25, "offset": 32, "size": 72 }
```

  - `cmd`：load command 的 u32 原值（按头部字节序读取），保留 `LC_REQ_DYLD`（`0x80000000`）等高位标志，不映射名字；未知值同样原样输出。
  - `offset`：该命令头距文件起点的字节偏移。
  - `size`：`cmdsize`，含 8 字节命令头本身。
- 头部长度：32 位 `mach_header` 为 **28** 字节，64 位 `mach_header_64` 为 **32** 字节。头不完整（含只够魔数或只够 cpu/filetype 的短文件）→ 空数组。
- 扫描范围：从头部末尾起，至多 `ncmds` 条，并且不超出 `头长 + sizeofcmds`（两者均为偏移 16 / 20 的 u32，按魔数字节序读取）。两者矛盾时取先到者：`ncmds` 更少则只列 `ncmds` 条；`sizeofcmds` 更短则在声明终点停止。
- 每条命令：剩余范围不足 8 字节则停止；`cmdsize < 8` 停止；32 位要求 `cmdsize` 为 4 的倍数、64 位要求为 8 的倍数，否则停止；命令终点必须同时不超出声明范围（`sizeofcmds`）与实际可用范围（可 seek 文件为文件大小，stdin 为已读前缀），否则停止且该项不列入。偏移加法均为无回绕的 64 位运算；seek 前确认偏移能装入 `std::streamoff`。
- 可 seek 文件：前缀内的命令头直接取自前缀；超出前缀时 seek 到命令头并只读 8 字节，确认终点不越界后跳过 payload。**不按 `ncmds` / `cmdsize` 分配缓冲区**，也不把 payload 读入内存。`bytes_read` 只增加超出前缀后实际读到的命令头字节，不含被跳过的 payload；命令头读不满 8 字节时停止，实际读到的字节仍计入。
- stdin 不可 seek：只用已读 64 KiB 前缀，不为补齐而继续读取；跨出前缀的项不列入。
- 损坏、越界、截断：停止，保留此前完整项，不列入未完成的那一项。kind 仍为 `macho`，退出码 **0**。这只表示嗅探成功，不代表文件是合法 Mach-O。
- 最多 100000 项。达到上限后停止，保留这 100000 项，不再读取下一条命令头，退出码 0。
- 打开、类型检查与基础读取错误保持原退出码（目录 3、不存在 4、无权限 5、I/O 1）。
- `-q` 仍只输出 kind。
- 与 `--entries` / `--chunks` / `--sections` 互不排斥。`--pe` 的「非 PE → 退出码 3」优先：对 macho 传 `--pe` 仍是 `invalid_input` / **3**，不输出 load command 列表。

人类轨与 JSON 共用同一 `macho.load_commands`。空数组也输出：人类轨为 `Load cmds:  0`，JSON 为 `"load_commands": []`。`--macho-links` 的名称与版本不写入 `load_commands`；同用时字段仍只有 `cmd` / `offset` / `size`，链接元数据只出现在 `links`（§2.19）。

### 2.17 `--custom-names`（v0.11，本版新增）

扩展现有 WASM section 扫描（§2.15），不新建通用解析器。只读取自定义节（`id=0`）payload 开头的名称字符串，**不解析 name 节内部子段、export、function、code 或其他 payload**。

规则：

- 未同时传入 `--sections`：用法错误。在打开或读取任何路径之前退出码 **2** / `usage_error`，`result=null`。路径缺失、路径不存在或零路径都不改变这一点：先拒绝 flag 组合，不产生 4。
- 与 `--sections` 同用，但目标不是 wasm：与单独 `--sections` 一样忽略，不新增结果字段。人类轨与 JSON 和不加这两个 flag 相同（示例 8）。
- 开了 `--sections` 但没开 `--custom-names`：section 对象仍只有 `id` / `offset` / `size`，没有 `name`。人类轨行仍是 `id offset size`。
- `version≠1`：仍是 `sections: []`，不读名称。
- `id≠0`：不加 `name`，不读该节 payload。
- `id=0`：在已确认的 payload 起点读取名称，该项增加 `name`：
  - 长度是 payload 内的 u32 LEB128，规则与 section 长度相同：最多 5 字节，第五字节高 4 位必须为 0，不要求最短编码，不接受第 6 字节。
  - 紧随其后的字节必须是严格 UTF-8：拒绝超长编码、UTF-16 代理项、大于 U+10FFFF 的码点，以及截断的序列。空名称（长度 0）合法，`name` 为 `""`。
  - 成功时 `name` 为该字符串。坏 LEB、名称超出本节 payload（含声明长度跨入下一节）、非法 UTF-8、单条名称超过 4096 字节，或本文件名称预算不足：`name` 为 JSON `null`。该项仍保留原来的 `id` / `offset` / `size`。
- 失败后从该节已知的下一边界（payload 起点 + `size`）继续，不把失败名称的未读部分吃进下一节。section 头本身仍然截断即停（§2.15），名称失败不取消已确认的节。
- 单条名称上限 **4096** 字节，不含长度 LEB。超过上限时 `name=null`，不读取名称正文。
- 每个文件累计尝试读取的名称字节最多 **1 MiB**（1048576）。计入的是长度 LEB 与名称正文里实际读到的字节，失败读取也计入。预算在读取前已经用尽时，后续自定义节仍列入且 `name=null`，不再为名称读任何字节。未实际读到的字节不计入预算，也不计入 `bytes_read`。
- 不按不可信长度分配。只有长度已经确认 ≤4096、并且整个名称落在本节 payload 内时，才按该长度逐字节读取。
- 名称之后的剩余 payload，以及非自定义节的全部 payload，仍按 §2.15 跳过。可 seek 文件不把剩余 payload 读入内存。
- `bytes_read` 增加超出嗅探前缀后实际读到的名称字节；被跳过的剩余 payload 不计入。stdin 的 64 KiB 前缀已计入嗅探读取，前缀内的名称不再重复累加。
- stdin 沿用 §2.15：节必须完整落在已读 64 KiB 前缀内才列入；名称只在该节 payload 内读取。节数上限仍是 100000。
- 名称失败不是命令失败，退出码仍为 **0**。`-q` 仍只输出 kind。`--pe` 的「非 PE → 退出码 3」优先。

人类轨与 JSON 共用同一模型。自定义节成功时，人类轨在 `id offset size` 后追加双引号名称；`name=null` 追加无引号的 `null`；空名称是 `""`。非自定义节没有第四字段。

人类轨转义，避免控制序列原样输出：`\` → `\\`，`"` → `\"`，换行 → `\n`，回车 → `\r`，制表符 → `\t`，其余字节 `< 0x20` 与 `0x7F` → `\xHH`（小写十六进制）。UTF-8 非 ASCII（包括中文）原样输出。JSON 字符串由序列化器转义，值与人类轨是同一字符串。

```json
{ "id": 0, "offset": 10, "size": 4, "name": "节" }
{ "id": 0, "offset": 16, "size": 2, "name": null }
{ "id": 1, "offset": 20, "size": 0 }
```

### 2.18 `--hex`（v0.12，本版新增）

只预览嗅探时**已经读入**的原始前缀，不是 hexdump。

规则：

- `N` 必填。语法是无符号十进制整数：只允许 `0-9`，不允许正负号、空格、小数点、`0x` 前缀或前导零。数值范围 **1–4096**（含）。`4096` 合法，`0`、`4097`、`01`、`+8`、`-1`、`1.5`、`0x10` 均非法。
- 缺值、重复、非法或越界：在打开路径、探测文件类型、读 stdin 或任何其它 I/O 之前退出码 **2** / `usage_error`，`result=null`。路径不存在、路径是目录或零路径都不把这次失败改写成 4 / 3。
- 合法时，从偏移 **0** 取 `min(N, 已有前缀长度)` 字节。前缀就是本次嗅探已经放进 64 KiB 缓冲的那些字节。不为凑满 N 再 `read`、`seek`，也不把 stdin 读到 EOF。
- 空文件或已读 0 字节：`hex` 为 `""`。短于 N 时只输出已有字节。BOM、NUL 与高位字节按原始字节编码，不做文本解释，也不剥 BOM。
- 成功且开启时，`result.files[].hex` 是小写连续十六进制：无空格、无 `0x`。未开启，或该条目失败（含 `--pe` 把非 PE 改写成失败）时**省略**该键，不写 `null`。
- 人类轨在 §2.4 的既有字段之后追加 Hex 段，与 JSON 使用同一字符串。每行 16 字节（32 个 hex 字符），两格缩进；末行可以更短。空字符串只有 `Hex:`。`-q` 仍只输出 kind。同时 `--json` 时 stdout 只有 JSON。
- `bytes_read` 口径不变。`--hex` 不加、也不减任何字节。与 `--sections` / `--custom-names` / `--pe` / `--entries` / `--chunks` / `--load-commands` 同用时，那些 flag 的字段和额外读取保持原样。
- 远偏移 PE：识别仍可用改写 `e_lfanew` 后的紧凑缓冲，但 `hex` 必须来自 seek 之前的原始缓冲。偏移 `0x3C` 仍是文件里的原始 `e_lfanew`，不能变成紧凑缓冲里的 `0x40`。

```json
{ "path": "prefix.bin", "ok": true, "hex": "efbbbf00ff41" }
```

### 2.19 `--macho-links`（v0.13）

仅当该路径已被 §2.3 判定为 `macho` 时生效。与 `--load-commands` 共用 §2.16 的同一次命令遍历：100000 条上限、对齐、`sizeofcmds` / 可用终点，以及无回绕的 uint64 边界检查都不变。命令头本身损坏、错对齐、`cmdsize < 8` 或超出可用范围时，仍按 §2.16 停止，不列入未完成的那一项。

只识别 Apple `mach-o/loader.h` 里的这些命令，常量含官方的 `LC_REQ_DYLD`，不把普通命令再或上 `0x80000000` 当成同一种：

| cmd | 值 | kind | 固定结构 |
|-----|----|------|----------|
| `LC_LOAD_DYLIB` | `0x0c` | `load` | `dylib_command` 24 字节 |
| `LC_ID_DYLIB` | `0x0d` | `id` | 同上 |
| `LC_LOAD_WEAK_DYLIB` | `0x80000018` | `weak` | 同上 |
| `LC_REEXPORT_DYLIB` | `0x8000001f` | `reexport` | 同上 |
| `LC_LAZY_LOAD_DYLIB` | `0x20` | `lazy` | 同上 |
| `LC_LOAD_UPWARD_DYLIB` | `0x80000023` | `upward` | 同上 |
| `LC_RPATH` | `0x8000001c` | `rpath` | `rpath_command` 12 字节 |

其它命令（含未知值与高位未知值）不进入 `links`，但若同时开了 `--load-commands` 仍留在 `load_commands`。`links` 保持这些命中项的 load command 顺序。

`dylib_command` 在 8 字节命令头之后是 `lc_str` 偏移、`timestamp`、`current_version`、`compatibility_version`，都是按头部字节序读取的 uint32。`rpath_command` 只有 `lc_str` 偏移。字符串偏移相对本命令起点，必须落在固定结构之后、`cmdsize` 之内。NUL 必须出现在命令边界内。名称正文最多 4096 字节，必须是严格 UTF-8；空名称合法。非法 UTF-8、超长、无 NUL、偏移指向头部或越界时 `name` 为 null，不插入 U+FFFD。

规则：

- 非 macho：忽略（示例 7b）。不出现 `Links` 行，JSON `macho` 仍为 null。
- 不加 `--macho-links`：不出现 `links` 键。
- 加上且为 macho：`macho.links` 恒为数组。fat 为 `[]`，不进入 slice。thin 每项为：

```json
{
  "cmd": 12,
  "offset": 32,
  "size": 56,
  "kind": "load",
  "name": "/usr/lib/libSystem.B.dylib",
  "timestamp": 7,
  "current_version": 66051,
  "compatibility_version": 65536
}
```

- dylib 六种在固定结构完整时给出三个 uint32 原值，包括 0。rpath 这三个字段恒为 null。固定结构超出 `cmdsize` 或读不满时，这三个字段与 `name` 都是 null，但该项仍保留。
- 命令头有效而元数据坏、截断或名称预算用尽：保留该项，取不到的字段为 null，并按已经验证的 `cmdsize` 继续。退出码仍是 0。这只表示嗅探成功，不表示文件是合法 Mach-O。
- 单名称最多读 `min(命令内剩余, 4097, 剩余预算)` 字节来寻找 NUL。4097 含结尾 NUL。每个文件名称扫描预算 1 MiB（1048576），失败扫描同样计入。预算在读取前已用尽时，后续链接项仍列入且 `name=null`，不再为名称读任何字节。
- 可 seek 文件只 seek 到固定字段和这段有界名称，不按 `cmdsize` 分配，不把 seek 跨度计入 `bytes_read`。前缀里已经读过的字节不重复累加。
- stdin 只用既有 64 KiB 前缀，不为该选项继续 drain。命令必须完整落在前缀内才列入；名称只在这些字节中查找，否则 `name=null`。
- `-q` 仍只输出 kind。`--pe` 优先：对 macho 传 `--pe` 仍是退出码 3。

人类轨版本格式见 §2.4。JSON 不把 `X.Y.Z` 替换掉原始整数。

### 2.20 `--pe-links`（v0.14，本版新增）

仅对 §2.3 判定为 `pe` 的成功条目生效。非 pe 忽略，JSON `pe` 仍为 null。不传时不新增键、不额外 seek。可单用或与 `--pe` 同用：后者的 `sections` / `imports` 与新字段共存，且仍对非 PE 返回 3。

依据 Microsoft PE/COFF 的 delay-load descriptor 与 export directory，只做有界只读摘要，不解析导入符号、bound import、forwarder 目标、地址/序号表或依赖图。

- delay-load：Optional Header 的 DataDirectory[13]。PE32 的目录始于偏移 96，PE32+ 始于 112；`NumberOfRvaAndSizes < 14`、目录缺失、RVA 或 size 为 0 时为 `[]`。在目录声明 size 内逐条读取 32 字节 `IMAGE_DELAYLOAD_DESCRIPTOR`，遇到全零项或 DllName 字段为 0 停止。最多 100000 条；完整描述符保持原顺序，名称失败保留 null。
- Attributes bit 0 为 1：DllName 是 RVA。为 0：老式 VA，用 ImageBase 换算（PE32 可选头偏移 28 读 u32，PE32+ 偏移 24 读 u64）；下溢、差值超出 u32、ImageBase 缺失或无法映射时 name=null。其它 Attributes 位不改变 bit 0 语义。
- 导出：DataDirectory[0]，目录缺失、RVA 或 size 为 0 时 `exports=null`。目录存在即保留摘要对象；只在声明 size 和实际可用范围内读取至多 40 字节 `IMAGE_EXPORT_DIRECTORY`，每个完整字段单独保留，取不到为 null。
- 摘要字段：`name` 是目录 Name RVA 的名称；`ordinal_base`、`function_count`、`name_count` 分别为偏移 16 / 20 / 24 的 u32 原值。`names` 来自偏移 32 的 AddressOfNames 指向的 u32 RVA 数组，保持表内顺序，最多 100000 项。`name_count` 保留原计数，不改写成截断长度。已读到完整 RVA 的项即保留，名称读不到为 null；截断的下一 RVA 不列入。只有序号的函数不进 names，不读取 AddressOfFunctions 或 AddressOfNameOrdinals，也不解析 forwarder。
- 所有 RVA 映射复用 §2.9 v0.7.1 的 64 位无回绕节区间规则；至多读取 1024 个节的必要映射字段。可选头也只读必要字段，不按 RVA 区间分配内存。
- 单名称最多扫描 4097 字节（含 NUL），正文最多 4096 字节。只在实际可用范围内有界找 NUL；严格 UTF-8，空名称合法。无 NUL、超长、非法 UTF-8、RVA 无法映射为 null。
- 单文件 delay 与 export 共用 1 MiB（1048576）名称扫描预算，按 delay、导出目录名称、导出名表的顺序扣减；失败扫描实际取得的字节也计入。预算耗尽后条目仍保留，但名称为 null，不再读取名称正文。
- 可 seek 文件只 seek 必要字段与有界名称，不读取节 raw、不分配偏移空洞；`bytes_read` 只加前缀之外实际读到的字节，失败的部分读取也计入，seek 跨度不计入。
- stdin 只用既有 64 KiB 前缀，不为本 flag 继续读。前缀外字段为 null，保留已经解析的部分。目录损坏、截断或名称失败不影响嗅探成功，退出码仍为 0。

开启时 JSON `pe.delay_imports` 恒为 string|null 数组，`pe.exports` 为 null 或：

```json
{
  "name": "sample.dll",
  "ordinal_base": 1,
  "function_count": 3,
  "name_count": 2,
  "names": ["Alpha", null]
}
```

人类轨在 Machine/Format/Subsystem 与可选 Sections/Imports 之后追加：

```text
Delay imports: 1
  "DELAY.dll"
Exports:    "sample.dll" 1 3 2
  "Alpha"
  null
```

`Delay imports:` 后一个空格加计数。`Exports:` 后顺序为 name、ordinal_base、function_count、name_count，名称为双引号转义字符串（沿用 §2.17），缺失字段为无引号 null。无导出目录为 `Exports:    null`。不截断人类轨名称列表；`-q` 仍只有 kind。

示例即契约：`headx --pe-links samples/fixtures/tree/docs/README.md` 可实跑，非 PE 忽略，与默认输出字节相同；成功路径与边界用合成 PE32 / PE32+ 夹具。测试覆盖两目录并存/单独存在、RVA/VA、VA 下溢与无法映射、NUL/超长/预算、100000 名上限、截断与目录数量不足、stdin 前缀内外、默认字节兼容、非 PE 忽略、与 `--pe` 共存及双轨 golden。

门禁：Windows default configure/build/完整 ctest 与 headx smoke 无 SKIP；独立唯一 Ninja Release 目录实跑版本/帮助/completion pwsh/man 与只读 kernel32.dll。WSL 普通用户从提交分支克隆到 mktemp 新目录，记录并比对 HEAD，生成 samples，再 default configure/build/完整 ctest；独立 Release 实跑版本与合成 PE。日志在仓库外，管道 pipefail；git diff --check 干净。缺门禁则保留分支，不集成。本机 kernel32.dll 仅探索，不作断言门禁，不执行被检视文件。

### 2.21 shell 补全上下文修复（v0.14.1）

本补丁保持文件读取、解析、JSON schema、退出码和命令面不变；只修复已有静态补全工件，envelope 版本升为 `0.14.1`。

- PowerShell / Bash 只根据光标之前的已完成参数决定上下文，不受光标后已有参数干扰。`--hex N` 与 `--hex=N` 只给合法数值建议，值不误认成位置参数。
- 第一个位置参数之前才可建议 `completion` / `man`；已有数据选项或文件路径时不建议工件命令。`completion` 的一个 shell 参数完成后不重复建议 shell。
- `--` 结束选项解析，后续仅按路径补全；其后的 `--hex`、`completion` 等名字均为路径。已进入工件命令的 `completion -- <shell>` 仍补全 shell。
- 路径补全保留空格、单引号、美元符等文件名，不将一条路径拆成多个参数；PowerShell 使用自带文件补全 API，Bash 使用带引号的文件名数组并声明 filenames 模式，`~/` 使用 HOME，而 `~user/` 从本机账户数据库解析（getent 或 /etc/passwd），不将 HOME 覆盖值当作命名用户的家目录，也不执行用户输入。zsh 同步上下文规则并用原生 `_files`。
- 版本唯一由本工具 CMake 配置提供，测试继承相同编译定义；移除静默返回旧版本的 fallback，不新增构建入口。

回归纳入 CTest：PowerShell 实际 `CommandCompletion.CompleteInput`、Bash 实际补全函数，覆盖数值、等号形式、参数结束、特殊路径、路径后不荐子命令及中间光标。zsh 若本机已有则运行语法和补全上下文检查，缺失单列未实跑，不安装依赖。

本版必需门禁：Windows 全量 default CTest、独立 Release 构建与完整 CTest、PowerShell 补全、本次产物 version/help/关键 CLI 和零 SKIP smoke；WSL 普通用户在指定提交的新 clone 内运行全量 Debug/独立 Release CTest、Bash 补全、本次产物 version/help/关键 CLI 和 smoke。实际日志与结果归档到对应批次，不以本文门禁要求冒充已通过。

## 3. 退出码表

退出码语义严格继承 conventions §2，本表只填 headx 触发场景，不改写 0–5/124 的含义。

| 退出码 | 含义 | headx 触发场景 |
|--------|------|----------------|
| 0 | 成功 | 全部路径识别完成（含 `unknown`：已成功读头，只是未匹配已知格式；含 zip `--entries` 列出 0 个名字；含 png `--chunks` 列出 0 个 chunk；含 pe `--pe` 列出 0 个节/DLL；含 wasm `--sections` 列出 0 个 section，或在截断/坏长度/越界处停止并保留已收集项；含 `--custom-names` 读到空名称、合法名称，或名称失败而 `name=null` 并继续后续节；含 macho `--load-commands` 列出 0 条（含 fat），或在损坏/越界/截断/上限处停止并保留已收集项；含 `--hex` 预览空前缀或短前缀；含 `kind=macho` / `wasm` / `webp` / `bmp` / `tiff`） |
| 1 | 一般性失败 / 结果为否 | 多文件中有失败条目（与成功条目并存时取最大值）；读中途 I/O 错误 |
| 2 | 用法错误 | 未知 flag、零个路径、`--custom-names` 未与 `--sections` 同用、`--hex` 缺值 / 重复 / 非法 / 越界（均在 I/O 前拒绝） |
| 3 | 输入无效 | 路径是目录（`is_directory`）；路径或符号链接目标不是普通文件（`invalid_input`，含 FIFO / socket / 字符设备 / 块设备，不打开）；路径参数为空字符串；**对非 PE 传 `--pe`（`invalid_input`，含 bmp / tiff）** |
| 4 | 资源不存在 | 顶层文件不存在（单文件即为整次命令 4；多文件时该条目 4，最终取最大） |
| 5 | 权限不足 | 顶层文件无权限读取 |
| 10-63 | 工具自定义 | 暂无占用（本版不占用自定义段） |
| 124 | 超时 | 预留（本版无超时控制，此码不会出现） |

本版实际可能出现的退出码：**0、1、2、3、4、5**（10–63 与 124 不出现）。截断、坏 LEB128、section 越界、自定义节名称失败，以及 load command 损坏、越界、截断或达到上限，链接名称失败或名称预算用尽，都不是失败，退出码仍为 0。`--custom-names` 缺少 `--sections`，`--hex` 缺值、重复、非法或越界，以及 `completion` / `man` 的非法参数，都是用法错误 2。短前缀与空前缀的 `--hex` 仍是成功。

`unknown` **不是**失败：操作已执行且给出了头部信息，退出码 **0**。对其传 `--pe` 则变为 3。`kind=macho` / `wasm` / `webp` / `bmp` / `tiff` 同样是成功（0）。

报错策略：

- **多文件**：continue，最终退出码 = 各条目退出码的最大值。
- **用法错误（2）**：发生在 I/O 之前，`result=null`。
- 仅当**恰好一个**路径且该路径不存在/无权限时，整次命令直接 4/5（与「最大值」一致）。JSON 始终带 `result.files`（失败条目 `ok=false`），用法错误除外。

## 4. JSON 输出

### 4.1 Envelope

envelope 结构固定（conventions §3.2），字段一律 snake_case。`command` 恒为 `headx`。

成功示例（对应 §2.6 示例 2）：

```json
{
  "tool": "headx",
  "version": "0.16.1",
  "command": "headx",
  "ok": true,
  "result": {
    "files": [
      {
        "path": "samples/fixtures/tree/src/main.cpp",
        "ok": true,
        "kind": "text",
        "size": 25,
        "modified": "2026-09-16T00:00:00Z",
        "magic": "696e7420",
        "bytes_read": 25,
        "error": null,
        "pe": null,
        "elf": null,
        "macho": null,
        "wasm": null,
        "png": null,
        "jpeg": null,
        "gif": null,
        "webp": null,
        "bmp": null,
        "tiff": null,
        "zip": null,
        "pdf": null,
        "json": null,
        "text": { "encoding": "utf-8", "preview": "int main() { return 0; }" }
      }
    ]
  },
  "error": null
}
```

`--entries` 且 kind=zip 时，`zip` 为：

```json
{ "local": true, "entries": ["hello.txt", "dir/"] }
```

不加 `--entries` 时 `zip` 仅为 `{ "local": true }` 或 `{ "local": false }`，无 `entries` 键。

同时给出 `--entries --diagnose` 时，每个 ZIP 报告还包含 `diagnostic`。例如一个只读到文件头的短输入会得到以下对象。

```json
{ "local": true, "entries": [], "diagnostic": { "status": "incomplete", "reason": "end_not_found" } }
```

`--chunks` 且 kind=png 时，`png` 为：

```json
{
  "width": 1,
  "height": 1,
  "bit_depth": 8,
  "color_type": 2,
  "chunks": [{"type": "IDAT", "length": 12}, {"type": "IEND", "length": 0}]
}
```

不加 `--chunks` 时 `png` 仅为宽高/位深/色型，无 `chunks` 键。

`--pe` 且 kind=pe 时，`pe` 为：

```json
{
  "machine": "x64",
  "pe_format": "pe32+",
  "subsystem": 3,
  "sections": [{"name": ".text", "virtual_size": 1234, "raw_size": 1536}],
  "imports": ["KERNEL32.dll"]
}
```

不加 `--pe` 时无 `sections` / `imports` 键。不加 `--pe-links` 时无 `delay_imports` / `exports` 键；两者都不加时 `pe` 仅为 `machine` / `pe_format` / `subsystem`。`--pe-links` 的 schema 见 §2.20。

kind=macho 且 thin 时，`macho` 为：

```json
{
  "fat": false,
  "bits": "64",
  "endian": "le",
  "cpu": "arm64",
  "filetype": "execute",
  "nfat_arch": null
}
```

kind=macho 且 fat 时，`macho` 为：

```json
{
  "fat": true,
  "bits": "32",
  "endian": "be",
  "cpu": null,
  "filetype": null,
  "nfat_arch": 2
}
```

thin 与 fat 键集固定；非 macho 时 `macho` 为 `null`。

`--load-commands` 且 kind=macho 时，`macho` 另有 `load_commands`（空列表也输出；fat 恒为 `[]`）：

```json
{
  "fat": false,
  "bits": "64",
  "endian": "le",
  "cpu": "arm64",
  "filetype": "execute",
  "nfat_arch": null,
  "load_commands": [
    { "cmd": 25, "offset": 32, "size": 72 },
    { "cmd": 2147483688, "offset": 104, "size": 24 }
  ]
}
```

不加 `--load-commands` 时 `macho` 无 `load_commands` 键。`cmd` 为 u32 原值（含 `0x80000000` 等高位标志），`offset` 为命令头的文件偏移，`size` 为含 8 字节头的 `cmdsize`。`--macho-links` 时另有 `links`（§2.19）；不加该 flag 时无此键。JSON 的 `current_version` / `compatibility_version` / `timestamp` 是原始 uint32，不是 `X.Y.Z` 字符串。

kind=wasm 且不加 `--sections` 时，`wasm` 为：

```json
{ "version": 1 }
```

`--sections` 且 kind=wasm 时，`wasm` 为（空列表也输出 `sections`）：

```json
{
  "version": 1,
  "sections": [
    { "id": 1, "offset": 8, "size": 4 },
    { "id": 0, "offset": 14, "size": 3 }
  ]
}
```

`--sections --custom-names` 且 kind=wasm 时，只有 `id=0` 带 `name`（失败为 `null`，空名称是 `""`）：

```json
{
  "version": 1,
  "sections": [
    { "id": 0, "offset": 8, "size": 4, "name": "节" },
    { "id": 0, "offset": 14, "size": 2, "name": null },
    { "id": 1, "offset": 18, "size": 0 }
  ]
}
```

非 wasm 时 `wasm` 为 `null`。`version` 为无符号整数（little-endian u32 原样）。`id` 为 0–255，`offset` 为 id 字节的文件偏移，`size` 为 payload 字节数。非 version=1 时 `sections` 为 `[]`。不开 `--custom-names` 时 section 对象没有 `name`。

kind=webp 时，`webp` 为：

```json
{ "width": 10, "height": 20 }
```

读不出宽高时两字段为 JSON `null`：`{ "width": null, "height": null }`。非 webp 时 `webp` 为 `null`。

kind=bmp 时，`bmp` 为：

```json
{ "width": 640, "height": 480, "bits_per_pixel": 24 }
```

三个字段在前缀不足时分别为 JSON `null`；负 DIB 高度输出绝对值，`INT32_MIN` 输出 `2147483648`。非 bmp 时 `bmp` 为 `null`。

kind=tiff 时，`tiff` 为：

```json
{ "byte_order": "little", "bigtiff": false }
```

非 tiff 时 `tiff` 为 `null`。

出错示例 — 单文件不存在（退出码 4）：

```json
{
  "tool": "headx",
  "version": "0.16.1",
  "command": "headx",
  "ok": false,
  "result": {
    "files": [
      {
        "path": "does-not-exist.bin",
        "ok": false,
        "kind": null,
        "size": null,
        "modified": null,
        "magic": null,
        "bytes_read": null,
        "error": { "code": "not_found", "message": "路径不存在：does-not-exist.bin" },
        "pe": null,
        "elf": null,
        "macho": null,
        "wasm": null,
        "png": null,
        "jpeg": null,
        "gif": null,
        "webp": null,
        "bmp": null,
        "tiff": null,
        "zip": null,
        "pdf": null,
        "json": null,
        "text": null
      }
    ]
  },
  "error": { "code": "not_found", "message": "路径不存在：does-not-exist.bin" }
}
```

`--pe` 用于非 PE（退出码 3）时该条目 `ok=false`、`kind=null`、`error.code="invalid_input"`。用法错误（退出码 2）形状：`result=null`，`error.code="usage_error"`。

> **定稿决策**：即使失败也保留 `result.files`（用法错误除外），便于脚本一次拿到每个路径的状态。多文件部分失败时顶层 `ok=false`、`error.code="partial_failure"`，各失败条目自带 `error`。

### 4.2 result schema

`result.files[]`：

| 字段 | 类型 | 可空 | 说明 |
|------|------|------|------|
| `path` | string | 否 | 用户输入原样（含 `-`） |
| `ok` | bool | 否 | 该条目是否成功读头 |
| `kind` | string | 失败时 null | §2.3 的 kind 名 |
| `size` | int64 | stdin / 失败时 null | 逻辑字节数。空 stdin 同样为 null，不因已读 0 字节写成 0。普通空文件为 0 |
| `modified` | string | stdin / 失败时 null | UTC ISO-8601 |
| `magic` | string | 失败时 null | 小写 hex，无空格 |
| `bytes_read` | int64 | 失败时 null | 实际读入用于嗅探（及 `--entries` / `--chunks` / `--pe` / `--sections` / `--custom-names` / `--load-commands` / `--macho-links` / `--pe-links` 额外读取）的字节。`--sections` 与 `--load-commands` 跳过的 payload 不计入；`--custom-names` 与 `--macho-links` 实际读到的名称字节计入。seek 跨度不计入。`--hex` 不改变该计数 |
| `hex` | string | 省略 | 仅 `--hex` 且该条目成功时出现。小写连续 hex；空前缀为 `""`。未开启或失败时省略该键，不写 `null`。见 §2.18 |
| `error` | object | 成功时 null | `{code,message}` |
| `pe` / `elf` / `macho` / `wasm` / `png` / `jpeg` / `gif` / `webp` / `bmp` / `tiff` / `zip` / `pdf` / `json` / `text` | object | 非对应 kind 时 null | 见下 |

**`pe`**：`machine`（string，如 `x64` / `i386` / `arm64`，未知则 `0xNNNN`）、`pe_format`（`pe32` / `pe32+`）、`subsystem`（int 或 null）。`--pe` 时另有 `sections`（对象数组，每项 `name` / `virtual_size` / `raw_size`）与 `imports`（字符串数组，DLL 名，顺序与导入目录一致）。`--pe-links` 时另有 `delay_imports`（string|null 数组）与 `exports`（null 或 `name` / `ordinal_base` / `function_count` / `name_count` / `names` 摘要），见 §2.20。

**`elf`**：`elf_class`（`32` / `64`）、`endian`（`le` / `be`）、`type`（`rel` / `exec` / `dyn` / `core` / `0xNNNN`）、`machine`（常见名或 `0xNNNN`）。

**`macho`**：`fat`（bool）、`bits`（`32` / `64`，读不到则 null）、`endian`（`le` / `be`）、`cpu`（thin 有完整 cputype 时给出，fat 恒 null）、`filetype`（thin 有完整 filetype 时给出，fat 恒 null）、`nfat_arch`（fat 为整数，thin 恒 null）。`--load-commands` 时另有 `load_commands`（对象数组，每项 `cmd` / `offset` / `size`；fat 为空数组）。`--macho-links` 时另有 `links`（对象数组，每项 `cmd` / `offset` / `size` / `kind` / `name` / `timestamp` / `current_version` / `compatibility_version`；fat 为空数组）。映射见 §2.10、§2.16 与 §2.19。

**`wasm`**：`version`（无符号整数，little-endian u32 原样；常见为 1）。`--sections` 时另有 `sections`（对象数组，每项 `id` / `offset` / `size`；`version` 不是 1 时为空数组）。`--custom-names` 时仅 `id=0` 另有 `name`（字符串或 `null`）。映射见 §2.15 与 §2.17。

**`png`**：`width` · `height` · `bit_depth` · `color_type`（整数或 null）。`--chunks` 时另有 `chunks`（对象数组，每项 `type` 四字符、`length` 无符号整数；顺序与文件一致，不含第一个 IHDR）。

**`jpeg`**：`width` · `height`（整数或 null）。

**`gif`**：`version`（`87a` / `89a`）、`width` · `height`。

**`webp`**：`width` · `height`（整数像素或 null）。来自第一个可解析的 VP8 / VP8L / VP8X；映射见 §2.12。

**`bmp`**：`width`（有符号整数或 null）· `height`（非负整数或 null）· `bits_per_pixel`（无符号整数或 null）。CORE 头尺寸按 uint16，其余按 int32；高度安全取绝对值。映射见 §2.13。

**`tiff`**：`byte_order`（`little` / `big`）· `bigtiff`（bool）。映射见 §2.14。

**`zip`**：`local`（bool）。`--entries` 时另有 `entries`（string 数组，中央目录文件名，顺序与目录一致）。还给出 `--diagnose` 时增加 `diagnostic`，状态、原因和上限见第 2.7 节。

**`pdf`**：`pdf_version`（string）。

**`json`**：`top_level`（`object` / `array`）。

**`text`**：`encoding`、`preview`。

序列化：非 ASCII 路径原样 UTF-8，不 `\uXXXX` 转义。人类轨与 JSON 轨共用同一 C++ 结构体。

### 4.3 错误码（error.code）

`usage_error` · `invalid_input` · `is_directory` · `not_found` · `permission_denied` · `partial_failure` · `io_error`

| code | 退出码 | 场景 |
|------|--------|------|
| `usage_error` | 2 | 非法 flag / 零路径 / `--custom-names` 未与 `--sections` 同用 / `--hex` 缺值、重复、非法或越界 |
| `invalid_input` | 3 | 空路径；对非 PE 传 `--pe`；路径或符号链接目标不是普通文件（不打开） |
| `is_directory` | 3 | 接到目录 |
| `not_found` | 4 | 顶层路径不存在 |
| `permission_denied` | 5 | 顶层无权限 |
| `partial_failure` | 1 | 多文件部分失败 |
| `io_error` | 1 | 读中途 I/O 错误 |

## 5. 平台与编码规则

- 所有文本输入按 UTF-8 处理（conventions §4）。Windows 下进程入口将宽命令行转为 UTF-8；打开文件使用 Unicode API。
- Windows 同时接受 `/` 与 `\`。输出 `path` 用用户输入原样。
- 长路径 `>260`：必要时加 `\\?\` 前缀。
- 始终按**二进制**读前缀，不做换行转换或 BOM 剥离（BOM 只用于判定 `text`/`json`）。
- `modified` 一律 UTC。测试不断言具体时间戳，只断言字段存在与 `Z` 后缀（文件）或 JSON `null`（stdin）。
- Linux/macOS：v0.7.1 及更早在 win-x64 实跑；其它平台交叉编译成功 ≠ 运行验证通过。v0.7.2 的 FIFO、FIFO 符号链接与 Unix socket 用例必须在 POSIX 实跑后才能合入；Windows 不构造这些节点。
- 退出码 5：Windows 无法稳定构造无权限文件时测试 SKIP 并注明；不因此改退出码表。

## 6. 非目标

- ❌ 不做完整解析器（JPEG 熵解码、ZIP 解压/CRC/方法/大小、PNG CRC/像素解码、JSON 合法性/schema）。`--pe` 不等于 dumpbin：本身不读 delay-load / 导出表（见 §2.20）。`--pe-links` 只读 delay-load DLL 与导出摘要、名称，不解析导入符号、bound import 或 forwarder 目标，不建依赖图。`--chunks` 只列类型与长度，不等于 pngcheck。Mach-O 不等于 `otool`：`--load-commands` 只给出 thin 命令头的 `cmd` / `offset` / `size`。`--macho-links` 只读七种链接命令的名称与原始版本字段，不解析 segment、符号或依赖图，不展开 `@rpath`，不解码 fat slice，不反汇编，不执行文件。`--sections` 不等于 wasm-objdump。`--custom-names` 只读自定义节开头的名称字符串，不解析 name 节内部、export、function、code，也不校验模块合法性。WebP 不等于 libwebp：不解码像素、不列 ANMF 动画帧。BMP 不解析像素偏移、压缩或颜色表；TIFF 不遍历 IFD/tag/strip/tile。
- ❌ 不做写回、不修改文件、不解压，因此不做 `--dry-run`。
- ❌ 不做完整 hexdump：`--hex` 只预览已读前缀（§2.18），不提供偏移选择、ASCII 栏、反向转换或 `--dump`。
- ❌ 不做 7z / tar。
- ❌ 不递归目录、不 glob。
- ❌ 不按扩展名猜测类型。
- ❌ 不做编码/换行转换（encx）；不做哈希（hashx）；不做体积统计（sizex）。
- ❌ 不从标准输入逐行读路径。含换行的文件名请用 NUL 分隔。
- ❌ 不在运行时生成 man / completion，也不安装到系统手册或 shell 配置。`headx man` 与 `headx completion bash|zsh|pwsh` 只输出内嵌静态文本。
- ❌ 不做 AI 增强层（确定性工具，conventions §12 对本工具不启用）。
- ❌ 不改 hashx / encx 源码；不与其它 C++ 工具同时改 CMake 根。

## 7. 架构

headx 是 C++ 线第二个工具。分层对齐 hashx 兄弟版（conventions §14 的 C++ 翻译），**不**提取 `libs/`（仍未到「三个工具因同一原因一起变化」）。

```
xutils-cpp/
├─ CMakeLists.txt              # 已含 apps/headx 与 tests/headx；本版不改
├─ vcpkg.json                  # 不追加依赖
├─ apps/headx/
│  ├─ CMakeLists.txt
│  └─ src/
│     ├─ main.cpp
│     ├─ cli/
│     ├─ core/                 # 嗅探（含 Mach-O / WASM / WebP / BMP / TIFF）、路径探测、ZIP 中央目录、PNG chunk、PE 节表/导入摘要、WASM section 索引（含自定义节名称）、Mach-O load command 索引、原始前缀 hex；禁依赖 CLI11
│     └─ output/               # 双轨；nlohmann-json 只出现在本层
└─ tests/headx/
```

### 7.1 依赖评估

按 [conventions.md §10](../conventions.md) 六列。C++ 线「AOT 兼容性」列填 **N/A**。

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| CLI11 | CLI 解析（平坦选项、短长 flag、`-vv`） | vcpkg `cli11` 已有 2.x | Boost.Program_options；手工 `getopt` | conventions §5 指定 C++ 用 CLI11；v0.12 不新增依赖 | N/A |
| nlohmann-json | `--json` envelope | vcpkg `nlohmann-json` 已有 3.x | jsoncpp；手写拼接 | 与 hashx 同源；仅 output 层引用 | N/A |
| doctest | 单测与命令级测试驱动 | vcpkg `doctest` 已有 2.x | Catch2 | 与 hashx 一致。**仅测试，不入发布物** | N/A |
| C++20 标准库 | `filesystem` / `span` / 二进制读 | 实现自带 | libpeconv；llvm Object；llvm MachO；wasm-tools；libwebp；libtiff | 只读既有格式头、BMP DIB 固定字段、TIFF 四字节魔数、WASM section 头与自定义节名称、Mach-O load command 头，不需要完整对象、WASM 或图像库；避免新 vcpkg 依赖 | N/A |

不链接 OpenSSL（那是 hashx 的）。根 `CMakeLists.txt` 的 `find_package(OpenSSL)` 保留给 hashx，headx 目标不使用。本机 `VCPKG_ROOT` 用 scoop vcpkg；`vcpkg.json` 不追加依赖。

## 8. 测试计划

对齐 conventions §6 三层。C++ 用 doctest；命令级拉起 `headx` 可执行文件。

### 8.1 核心单元测试（注入字节，不依赖真实大文件）

- 空缓冲 → `empty`。
- PNG 签名 + IHDR → `png`，宽高正确。
- `MZ` + 合法 `e_lfanew` + `PE\0\0` + PE32+ magic → `pe`，`machine=x64`。
- `7F ELF` 64-bit LE ET_EXEC → `elf`。
- `{` / `[`（含 UTF-8 BOM + 空白）→ `json`。
- `int main` UTF-8 → `text`。
- 随机二进制含 NUL → `unknown`。
- JPEG `FF D8 FF` + SOF → 宽高。
- 空 ZIP（仅 EOCD）→ 文件名列表为空。
- 含 `hello.txt` + `dir/` 的 store ZIP → `--entries` 列出这两个名字，顺序与中央目录一致。
- 通用标志 bit 11 的 UTF-8 文件名原样保留。
- 仅 IHDR 的 PNG → `--chunks` 给出空数组。
- IHDR + IDAT + IEND → `--chunks` 列出 IDAT 与 IEND，length 与类型顺序正确。
- 截断的后续 chunk → 只保留完整项。
- 可 seek 的大 payload：列出 type/length，不把 data 读进内存。
- 合成最小 PE32（1 节 + 1 个 DLL）→ `--pe` 列出该节三字段与 DLL 名。
- 截断的导入表 → `imports` 为空数组（已列出的节保留）。
- stdin 前缀内完整的小 PE → `--pe` 能列出。
- thin 32/64 LE/BE 与 fat 32/64 LE/BE 八种魔数 → `kind=macho`。
- thin 64 LE arm64 MH_EXECUTE → `cpu=arm64`、`filetype=execute`、`nfat_arch=null`。
- fat `CA FE BA BE` + `nfat_arch=2` → `fat=true`、`nfat_arch=2`、`cpu`/`filetype` 为 null。
- Java-like `CA FE BA BE` + major 52（nfat_arch=52）→ **不是** macho。
- thin 仅 4 字节魔数 → `kind=macho`，`cpu`/`filetype` 为 null。
- 合成 8 字节 `\0asm` + LE version=1 → `kind=wasm`，`wasm.version=1`。
- version=0 或其它整数仍报 `wasm`。
- 仅 4 字节 `\0asm`（不足 8）→ **不是** wasm。
- 空 WASM 模块（仅 8 字节头，version=1）→ `--sections` 给出空数组。
- 多段、自定义段（id=0）、零长度 payload → `id` / `offset` / `size` 与文件布局一致；不开 `--custom-names` 时不出现 name。
- `--custom-names`：空名称 `""`、中文名称、含控制字节的名称（人类轨转义，JSON 为原字符串）；五字节 LEB 名称长度；非法 UTF-8、跨节越界、超过 4096 字节 → `name=null` 且后续节仍在；名称预算恰好用尽后的下一自定义节 `name=null`，再下一节仍列入；非自定义节不加 `name`。
- 可 seek 文件只读名称字节，剩余 payload 不计入 `bytes_read`。声明长度超过 4096 时不按该长度读取正文。
- stdin 前缀内完整自定义节能读到名称；跨出 64 KiB 的下一节不列入。
- LEB128 截断或第五字节高 4 位非 0 → 停止并保留已收集项，退出码 0。
- payload 声明长度超出 EOF → 不列入该项。
- 可 seek 的大 payload：记录 size 并跳过，不按声明长度分配；`bytes_read` 不包含被跳过的 payload。
- 超过 100000 项时只保留前 100000 项。
- version≠1 → `sections` 为空数组，不扫描。
- stdin 前缀内完整的 section 列入，跨出 64 KiB 前缀的下一项不列入。
- Mach-O `--load-commands`（全部合成字节，不读本机真实 Mach-O）：thin 32/64 × LE/BE 四种变体列出相同的 `cmd` / `offset` / `size`；0 条命令为空数组；未知 cmd 与 `0x80000000` 高位标志原样保留。
- fat 输出空数组且不进入 slice；Java-like `CAFEBABE` 不是 macho，`--load-commands` 不产生 `macho`。
- 短头（28 / 32 字节不足）为空数组；`cmdsize < 8`、32 位非 4 对齐、64 位非 8 对齐时停止并保留此前项；`ncmds` 多于 `sizeofcmds` 可容纳、`sizeofcmds` 多于 `ncmds` 所需两种矛盾各自按先到者停止；跨越声明终点或文件终点的命令不列入；`ncmds` / `sizeofcmds` 取 `UINT32_MAX` 不溢出；声明近 4 GiB 的 `cmdsize` 不分配。
- 超过 100000 条时只保留前 100000 条，不读第 100001 条命令头。
- 可 seek 大 payload：越过 64 KiB 前缀的命令只读 8 字节命令头，`bytes_read = 65536 + 8`，不含 payload；尾部命令超出文件时保留此前项。
- stdin 只用 64 KiB 前缀：恰好落在边界的命令列入，少 1 字节则不列入，跨出前缀的下一项不列入。
- 不开 `--load-commands` 时无 `load_commands`；非 macho 忽略该 flag。
- 合成 `RIFF....WEBP` + VP8X canvas 10×20 → `kind=webp`，宽高 10 / 20。
- 合成 VP8 / VP8L 最小头 → 同样给出整数宽高。
- 仅 12 字节 `RIFF....WEBP`（无 chunk）→ `kind=webp`，`width` / `height` 为 `null`。
- 不足 12 字节、或 `RIFF....WAVE` → **不是** webp。
- BMP BITMAPCOREHEADER（DIB=12）按 uint16 读宽高和位深；BITMAPINFOHEADER（DIB=40）按 int32 读宽高。
- BMP 负高度取绝对值；`INT32_MIN` 高度安全输出 `2147483648`。
- BMP DIB 长度不在 12 / 40 / 52 / 56 / 108 / 124 时不命中；不足 26 字节不命中且不越界。
- classic TIFF 的 II/MM 两种字节序与 BigTIFF 的 II/MM 两种字节序均命中，`byte_order` / `bigtiff` 正确；不足四字节或版本不匹配不命中。
- `--hex`：空前缀得到 `""`；短前缀取 `min(N, 已有长度)`；4096 边界不包含第 4097 字节。BOM、NUL、高位字节按原始字节编码。
- 远偏移 PE 的 `hex` 取 seek 之前的原始缓冲；偏移 `0x3C` 不是改写后的 `0x40`。开启 `--hex` 不增加 `copied` / `bytes_read`。
- 大 WASM payload 上 `--sections` 与 `--hex` 同用时，section 列表不变，`bytes_read` 不因 `--hex` 增加。

### 8.2 命令级 golden（人类轨 + `--json`）

- §2.6 九条示例逐条对应测试。
- `-q` 只输出 `text`（加 `--entries` 的非 zip、加 `--chunks` 的非 png、加 `--sections` 的非 wasm、加 `--sections --custom-names` 的非 wasm、加 `--load-commands` 的非 macho、加 `--hex` 的文本夹具仍只输出 `text`）。
- `-q --pe` 成功 PE 仍只输出 `pe`；非 PE 无 stdout kind（失败条目）。
- `-` stdin JSON 对象 → `kind=json`，`size`/`modified` 为 JSON null。
- 目录 → 退出码 3。
- 不存在 → 退出码 4（加 `--pe` 仍为 4，不改写成 3）。
- 零路径 → 退出码 2。
- `--help` 示例字符串与测试一一对应。
- 大 `e_lfanew`（超出 64 KiB 前缀窗）可 seek 文件、无 `--pe`：`kind=pe`，`bytes_read=65536+94`。
- 小型 MZ，`e_lfanew=UINT32_MAX`（文件远小于该偏移）：不按偏移分配，`kind=unknown`，`bytes_read` 等于已读前缀长度，退出码 0。
- 合法远偏移（文件内、可装入 `streamoff`、超出 64 KiB）：`kind=pe`，实际读取量为前缀窗口加 PE 头，而不是 `e_lfanew` 加头长。
- 节 `VirtualAddress` 贴近 `uint32` 上界且 `span` 相加会回绕：落在真实区间内的 Name RVA（含 `UINT32_MAX`）仍映射出 DLL 名；回绕后的低地址 RVA 不映射。
- Windows `/` 与 `\` 打开同一文件，`kind` 相同。
- 临时 zip：不加 `--entries` 时 JSON `zip` 无 `entries` 键；加 `--entries` 时列出文件名；人类轨出现 `Entries:`。
- ZIP 诊断覆盖空包、普通目录、损坏、信息不足、分卷和上限。核对 stdin 只读 64 KiB、ZIP64 定位器、偏移溢出、精确上限、伪空记录和路径清单部分失败。
- 默认嗅探 zip 仍报 `kind=zip` 与 `local`，退出码 0。
- 临时 png：不加 `--chunks` 时 JSON `png` 无 `chunks` 键；加 `--chunks` 时列出 IHDR 之后的项；人类轨出现 `Chunks:`。
- stdin 小 png `--chunks` 能列出。
- 默认嗅探 PE：JSON `pe` 无 `sections` / `imports` 键。
- `--pe --json` 打构建出的 `headx` 可执行文件：`kind=pe`，`sections` 非空。
- `--pe` 打 README.md → 退出码 3，`error.code="invalid_input"`。
- 临时合成 macho：`--json` 给出 `kind=macho` 与 `macho` 对象；`-q` 只输出 `macho`。
- stdin 小 macho → `kind=macho`，`size`/`modified` 为 JSON null。
- `--pe` 打合成 macho → 退出码 3。
- 非 Mach-O 的 JSON 含 `macho: null`；人类轨无 Fat/Bits/Cpu 行。
- 临时合成 8 字节 wasm：`--json` 给出 `kind=wasm` 与 `wasm.version`；不加 `--sections` 时无 `sections` 键；`-q` 只输出 `wasm`；人类轨出现 `Version:`、不出现 `Sections:`。
- stdin 8 字节 wasm → `kind=wasm`，`size`/`modified` 为 JSON null。
- `--pe` 打合成 wasm → 退出码 3；同时 `--sections` 仍为 3。
- 非 WASM 的 JSON 含 `wasm: null`；人类轨无 WASM `Version:` 行（文本夹具无该键值）。`--sections` 打文本夹具与默认输出相同。
- 临时合成多 section 的 wasm：`--sections --json` 与人类轨给出同一组 `id` / `offset` / `size`，且没有 `name`；`-q --sections` 仍只输出 `wasm`。
- `--custom-names` 单独出现（含指向不存在路径）退出码 2，`--json` 为 `usage_error` 且 `result=null`，不因路径不存在变成 4。
- `--sections --custom-names` 打文本夹具与默认输出相同。
- 临时合成自定义节：空名称、中文、控制字符的人类轨转义与 JSON 同源；非法 UTF-8 与跨节越界为 `name=null`，后续节的 `id` / `offset` / `size` 仍正确；非自定义节无 `name`。
- stdin `--sections --custom-names` 在 64 KiB 边界只保留完整节及其名称。
- stdin `--sections` 在 64 KiB 前缀边界只保留完整项。
- 临时合成 thin Mach-O 四种变体：`--load-commands --json` 与人类轨（`Load cmds:` + `cmd offset size` 行）给出同一组数值；`-q --load-commands` 仍只输出 `macho`；不加该 flag 时 JSON 无 `load_commands` 键、人类轨无 `Load cmds:` 行。
- 临时合成 0 命令、fat、短头、小 cmdsize、错对齐、数量矛盾、越界的 Mach-O：`--load-commands` 退出码 0，保留完整项，`bytes_read` 等于文件长度。
- stdin 恰好 64 KiB 的 thin Mach-O：边界上的命令列入，少 1 字节时不列入。
- 可 seek 大 payload：`--load-commands` 的 `bytes_read = 65536 + 8`，不加 flag 时为 65536。
- `--macho-links`：四种 thin 布局覆盖全部七种链接命令、UTF-8 名称、未知命令与高位未知 cmd。短结构、偏移指向头部、越界、无 NUL、非法 UTF-8 保留条目且对应字段为 null，并继续下一条。名称预算耗尽后继续。可 seek 大间隙的 `bytes_read` 只含命令头、固定字段和有界名称，不含 seek 跨度；与 `--load-commands` 同用时不把命令头再读一遍。stdin 不追加读取。fat 为 `links=[]`。非 Mach-O 忽略。不开该 flag 时无 `links` 键。`--pe` 仍优先。
- `completion bash|zsh|pwsh` 与 `man` 的 stdout 与内嵌模板逐字节相同，以 LF 结尾，无 CR、无 BOM。`-q` / `-v` / `--no-color` 不改变这些字节。缺参、非法 shell、多余参数、`--json` 与数据选项为退出码 2 且 stdout 为空。`-h` / `-V` 仍是帮助和版本。`headx -- man` 按路径处理。补全与 man 文本包含 `--macho-links`。
- `--pe --load-commands` 打合成 macho → 退出码 3、stdout 空；打合成 PE → `kind=pe`、`macho=null`；不存在路径仍为 4。
- 临时合成 RIFF/WEBP：`--json` 给出 `kind=webp` 与 `webp.width` / `webp.height`；`-q` 只输出 `webp`；人类轨出现 `Width:` / `Height:`。
- stdin 最小 WebP → `kind=webp`，`size`/`modified` 为 JSON null。
- `--pe` 打合成 webp → 退出码 3。
- 非 WebP 的 JSON 含 `webp: null`；人类轨文本夹具无来自 webp 的 Width/Height 行。
- 临时合成 BMP：人类轨出现 `Width` / `Height` / `Bits/pixel`；JSON `bmp` 三字段正确；`-q` 只输出 `bmp`。
- stdin BMP 使用相同规则；截断 BMP 不误判且不崩溃；非 BMP JSON 含 `bmp: null`。
- 临时合成 classic TIFF 与 BigTIFF：人类轨出现 `Byte order` / `BigTIFF`；JSON `tiff.byte_order` / `tiff.bigtiff` 正确；`-q` 只输出 `tiff`。
- stdin TIFF 使用相同规则；非 TIFF JSON 含 `tiff: null`。
- 不开 `--hex` 时成功 JSON 没有 `hex` 键，人类轨没有 `Hex:`。
- `--hex` 缺值、重复、`0` / `4097` / 前导零 / 正负号 / 小数 / `0x`：退出码 2，`--json` 为 `usage_error` 且 `result=null`。指向不存在路径或目录时仍是 2，不变成 4 或 3。
- 空文件 `--hex`：`kind=empty`，`hex=""`，人类轨只有 `Hex:`。短于 N 的文件只输出已有字节。
- `--hex 4096` 只取前 4096 字节；文件更长时 `bytes_read` 与不加 `--hex` 相同，hex 不含第 4097 字节。
- BOM、内嵌 NUL 与高位字节按原始字节编码为小写连续 hex。文件与二进制 stdin 同源；stdin 的 `size` / `modified` 仍为 null，包括已读 0 字节的 empty。超过 64 KiB 的 stdin 仍只读前缀，`--hex` 不把其余字节 drain 进 `bytes_read`。空普通文件 `size` 仍为 0。
- `-q --hex` 只输出 kind。`--json --hex` 的 stdout 是 JSON，含 `hex`，没有人类轨 `Hex:`。
- `--sections` 与 `--hex` 同用：section 的 `id` / `offset` / `size` 不变，`bytes_read` 不因 `--hex` 增加。
- 远偏移 PE：`kind=pe`，`bytes_read` 仍是 `65536+94`；`--hex` 在偏移 `0x3C` 给出文件内原始 `e_lfanew`，不是紧凑缓冲的 `40 00 00 00`。实际读取量与不加 `--hex` 相同。
- 失败条目（不存在、对非 PE 使用 `--pe`）省略 `hex`。成功与失败并存时，只有成功条目带 `hex`。

### 8.3 跨平台显式用例

- 夹具 `src/main.cpp` 为 LF 文本，三平台 `kind=text`。
- 路径分隔符（Windows）。
- stdin 与文件路径。显式 `-` 仍从管道读前缀。
- POSIX：临时 FIFO、指向 FIFO 的符号链接、Unix socket（或同等可安全构造的特殊节点）在打开前拒绝，退出码 **3** / `invalid_input`。普通文件与指向普通文件的符号链接仍识别。单路径人类轨错误在 stderr、`--json` 为 `invalid_input`；多路径成功与失败并存时退出码取最大值且 `error.code="partial_failure"`。测试有超时，只回收自己创建的进程。Windows 不跑这组节点。
- ZIP 中央目录文件名使用 `/`（ZIP 约定），不断言本机路径分隔符。
- PE 节名与 DLL 名按文件内字节，不断言本机路径分隔符。
- Mach-O 魔数、头字段与 load command 头按文件内字节序，不断言宿主 endian。合成 Mach-O 用例在 Windows / Linux 运行，**不**等于 macOS 平台验证。
- WASM version 按文件内 little-endian 读取，section 长度按无符号 LEB128 读取，不断言宿主 endian。
- WebP 宽高按文件内 little-endian / 24-bit 字段读取，不断言宿主 endian。
- BMP DIB 字段固定按 little-endian 读取，负高度用宽整数取绝对值，不断言宿主 endian。
- TIFF 字节序由签名报告，不按宿主 endian 改写。

### 8.4 退出码用例

- 0：成功识别 text / unknown / zip `--entries` / png `--chunks` / pe `--pe` / macho / macho `--load-commands`（含 fat 空数组与损坏后保留已收集项）/ wasm / wasm `--sections`（含截断后保留已收集项）/ wasm `--custom-names`（含名称失败后 `name=null`）/ webp / bmp / tiff / `--hex`（含空前缀与短前缀）。
- 1：多文件中一个不存在（最大码 4，若两文件一成功一 I/O 则为 1；构造「一成功 + 一 io」较难，以「一成功 + 一 missing」断言最终 4 为准；另测全部成功中的 unknown 仍为 0）。
- 2：无路径；未知 flag；`--custom-names` 未与 `--sections` 同用；`--hex` 缺值、重复、非法或越界。
- 3：目录；对非 PE 传 `--pe`；POSIX 上 FIFO、指向 FIFO 的符号链接、Unix socket（不打开）。
- 4：不存在。
- 5：无权限（Unix 去读权限；Windows 若无法构造则 skip 并注明）。

### 8.5 smoke

纳入 `scripts/smoke.ps1`：`ValidateSet` 含 `headx`；Ninja 产物 `xutils-cpp/build/apps/headx/headx.exe`；cmake/ninja/vcpkg 不可用时 SKIP。保留临时 zip 的 `--entries`、临时 png 的 `--chunks`、`--pe`、合成 Mach-O / WASM / WebP / BMP / TIFF 用例，以及 WASM `--sections` 与 Mach-O `--load-commands` 实跑。v0.11 把 `-V` 期望改为 `0.11.0`，并追加 `--custom-names` 缺少 `--sections` → 2、非 wasm 忽略、合成自定义节的空名称 / 中文 / 非法 UTF-8，以及人类轨控制字符转义。v0.12 把 `-V` 期望改为 `0.12.0`，并追加 `--hex` 非法参数 → 2、BOM/NUL/高位字节、4096 边界、空文件、quiet、与 `--sections` 组合，以及远偏移 PE 的原始 `e_lfanew`。v0.12.1 把 `-V` 期望改为 `0.12.1`，并用关闭的 stdin 断言显式 `-` 的空输入 `size` / `modified` 为 null、空普通文件 `size` 为 0；省略路径仍是用法错误 2。二进制 stdin 回归放在 doctest，冒烟的非空 stdin 仍按行传递，不拿来断言原始字节。`--pe` 打产物自身仅在 Windows 断言列出节表；Linux/macOS 产物不是 PE，改为断言退出码 3 / `invalid_input`。不改 `samples/generate.ps1`。CI（`release-cpp.yml`）以 `headx-v*` 在 windows-latest 编译并跑 `--version`/`--help`。v0.13 把 `-V` 期望改为 `0.13.0`，并把 headx 临时文件改到本次唯一目录，不删除调用方未知的旧固定路径。追加 `--macho-links` 的合成 thin / fat / 非 Mach-O、与 `--load-commands` 组合，以及 `completion` / `man`。v0.14 把版本期望改为 `0.14.0`，追加合成 PE32 的 `--pe-links` JSON / 人类轨 / quiet、与 `--pe` 共存、默认字段省略及非 PE 忽略。三 shell 补全与 man 包含该选项，工件命令拒绝数据选项。本机 `C:\Windows\System32\kernel32.dll` 只读实跑仅探索，不作断言门禁；Windows 和 WSL 的硬门禁见 §2.20。本版不改 workflow。

## 10. 未来演进（先记录，不实现）

| 演进项 | 说明 | 归属 |
|--------|------|------|
| 完整 hexdump | 偏移选择、ASCII 栏、反向转换 | 非目标。v0.12 的 `--hex` 只预览已读前缀 |
| WASM name 节内部 / export / function / code | 深字段 | 按需。v0.11 只读自定义节名称字符串，v0.12 不解析这些内容 |
| Mach-O segment / section / 符号、依赖图、`@rpath` 展开、fat slice | 深字段 | v0.13 只读 thin 链接命令的名称与原始版本，不做这些 |
| PE 导入符号 / bound import / forwarder 目标 / 地址与序号表 | PE 更深字段 | v0.14 只读 delay-load DLL 与导出摘要、名称；这些不实现 |
| `--guess` | 多候选与置信度 | 按需 |
| 把 completion / man 安装进 shell 或 man-db | 非目标。v0.13 只把静态文本写到 stdout |

## 早期版本演进记录（历史）

<details>
<summary>早期方案和版本沿革</summary>

> 不要复制 `head`，只显示文件的前部结构信息。v0.1 落地最小可用集——**只读魔数 + 少量固定偏移字段**。v0.2 把 ZIP `--entries` 升格为定稿。v0.3 把 PNG `--chunks` 升格为定稿。v0.4 把 `--pe` 深字段升格为定稿。v0.5 把 Mach-O 魔数识别升格为定稿。v0.6 把 WASM 魔数识别升格为定稿。v0.7 把 WebP 魔数识别升格为定稿。v0.7.1 修复 PE 远偏移与 RVA 回绕，v0.7.2 在打开前拒绝非普通文件。v0.8 新增 BMP 与 TIFF/BigTIFF 只读头识别：BMP 仅接受 `BM`、受支持 DIB 长度和至少 26 字节前缀，输出宽、高、位深；TIFF 仅识别大小端与 classic/BigTIFF 魔数。不遍历 TIFF IFD，不解码像素。v0.9 新增 `--sections`：仅对 `kind=wasm` 且 `version=1` 做有边界的 section 索引（`id` / `offset` / `size`）。不解析 custom name、export、function 或 code，不做完整模块校验。v0.10 新增 `--load-commands`：仅对 thin Mach-O（32/64 位、两种字节序）做有边界的 load command 索引（`cmd` / `offset` / `size`）。fat 输出空数组，不进入 slice；不解析 segment、符号、rpath 或 dylib 名，不做完整格式校验。v0.11 新增 `--custom-names`：必须与 `--sections` 同用，只对 WASM v1 的自定义节（`id=0`）读取 payload 开头的 u32 LEB 名称长度与严格 UTF-8 名称。不解析 name 节内部、export、function、code 或其他 payload。v0.12 新增 `--hex N`：只把已经读入的原始前缀预览成小写 hex，不做完整 hexdump、偏移选择、反向转换或 WASM export。v0.12.1 修复空 stdin：已读 0 字节仍为 `kind=empty`、退出码 0，但 `size` 与 `modified` 保持 null；已知大小为 0 的普通文件仍报告 `size=0`。不新增 flag，不实现 WASM export。v0.13 新增 `--macho-links`：对 thin Mach-O 在同一次 load command 遍历里读取 LC_LOAD_DYLIB、LC_ID_DYLIB、LC_LOAD_WEAK_DYLIB、LC_REEXPORT_DYLIB、LC_LAZY_LOAD_DYLIB、LC_LOAD_UPWARD_DYLIB 与 LC_RPATH 的名称与版本字段。不进入 fat slice，不展开 `@rpath`，不解析依赖图，不执行输入文件。并提供 `completion bash|zsh|pwsh` 与 `man` 静态工件。

</details>
