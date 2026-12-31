# jsoncheck — JSON 语法与基本结构校验器

> 版本：v0.15.1 · 技术栈：C#/.NET · 修订：2026-12-31

> 遵循 [docs/conventions.md](../conventions.md) 全局契约

## v0.15.1 重复键和指针的显示

`jsoncheck --duplicate-keys -` 发现重复键返回 1。Windows 上的 PowerShell 7.7.0 调用 .NET 11.0.0 的 `JsonDocument.Parse` 处理 `{"x\u001b[31m":1,"x\u001b[31m":2}`，`EnumerateObject()` 返回两个相同的 `Name`，都含实际 ESC。按 RFC 8259 §8.3 比较解码后的键，按 RFC 6901 构造指针，行列仍从原始输入定位。仅在显示时将 ESC 写成 `\x1b`，将字面反斜杠写成 `\\`。控制字符、双向控制符及 Unicode 行段分隔符均可见，中文保留。

单份报告、多文件与 JSONL 摘要、错误诊断和 `-v` 摘录使用同一规则。断言、质量汇总和结构比较中带双引号的字段仍为 JSON 字符串，例如 ESC 写作 `\u001B`。`--json` 的键、指针与消息保留解码值。`--get` 取值和 `--pretty` 正文沿用 JSON 序列化。

## v0.15.0 一屏查看校验入口

在窄终端排查配置时，先要知道怎样检查文件、提取值和判断是否可以继续。沿用 [ripgrep 的分层帮助](https://github.com/BurntSushi/ripgrep/blob/master/GUIDE.md) 思路，单独 `-h`（可带 `--no-color`）展示一个输入和两条可运行命令，提醒提取值的披露风险。`--help` 保留选项和示例，补齐退出码与 JSONL 排错方法。混合其他参数仍由原解析器处理，帮助不读取输入。

JSONL 按物理行计数，空行也是失败记录。先看 `--quality` 整批退出状态，失败时用 `--json` 的 `record_line` 定位。只有通过时才能把同一份原文交给日志统计，报告本身不作为事件输入。以中间有空行的三行输入和两行有效输入对照验收。

## v0.14.2 长值、长行和首错

以 `jsoncheck --json large.json` 检查单个大值。成功仍报告根类型、深度、去重后的根属性数或数组长度与完整字节数。普通检查、`--expect-type`、`-v`、`-q` 和对应的 JSONL 校验走同一分块路径。64 KiB 是复用的解析窗口，字符串值、数字和物理行可以跨过任意多个窗口。根对象的去重键名仍须按解码后的实际内容保存，内存随这些键增长。

[.NET 10 的 Utf8JsonReader 流式示例](https://learn.microsoft.com/dotnet/standard/serialization/system-text-json/use-utf8jsonreader#read-from-a-stream-using-utf8jsonreader)按 `BytesConsumed` 重交未读部分，遇到长词法单元时将数组翻倍。0.14.1 在 16 MiB 的单个数字上仍需为结尾分隔符或 EOF 增长缓冲。现在仅在官方解析器已经读过但还需要后续字节时缩短字符串内容和连续数字，保留转义、数字语法状态和原位置。语法仍交给官方解析器。按 [RFC 8259 §6、§7、§9](https://www.rfc-editor.org/rfc/rfc8259.html#section-6) 保留数值文法、字符串转义及既有 64 层容器限制。只校验数字写法，不将其转换成浮点数。

- 键与冒号之间的长空白可移到键前，保留原键、换行和冒号位置。遇到原行中的语法错误才向系统解析器补齐省略的列宽并重放当前块，无需重新读取输入。换行后按新行计列。孤立代理转义仍定位到原始起始引号。
- 只断言根节点存在或类型时，直接使用校验所得的根类型。仅统计根类型的质量报告同样适用。需要取值、美化、排序、检查重复键、断言子节点、判空串、核对枚举或比较结构时，仍保存一份完整文档或当前 JSONL 记录。比较还需保留另一侧的模型。
- 整份 JSON 语法失败后，分块检查释放词法缓存与去重集合，停止语法解析，继续统计字节和验证编码到 EOF。严格解码只处理新收到的字节。发现确定非法的 UTF-8 即可结束当前文档，返回 3 和 `invalid_encoding`，包括上游尚未关闭的管道。残缺多字节序列要等后续输入或 EOF 才能判断。逐行检查仍需读完该行，完整计数后继续下一行。
- `-v` 的错误上下文只保留 256 个 UTF-8 字节，覆盖短行或错误附近的片段。长行在错误附近前后各取约 128 字节，从而限制摘录和指针缩进的分配。截取时不切开字符，省略处标为 `...`。若错误指向早已移走的起始引号，则说明原行省略并给出位置。行列从 1 开始，列按原始 UTF-8 字节计算。
- `input_too_large` 表示当前操作必须保留的连续输入超出 .NET 10 的 `Array.MaxLength`（2,147,483,591 字节）。整份模型按原文件长度（含 BOM）和实际读取量检查，逐行模型按去除终止符后的行长检查。根对象键等无法缩短的未读片段也受连续数组限制。该边界只说明可表示长度，实际可用内存、键名集合、模型和输出仍影响容量。超限返回 3，普通整份报告的 `result` 为 null。JSONL 保留 `record_line`、`bytes`，位置为 null，继续后续记录。质量报告仅在存在此类记录时增加 `oversized_records`，这类行计入失败行，不计为语法错。按基准比较仍保留来源及行号。

验收包括长字符串、整数、小数和指数，跨窗口 UTF-8、代理对、截断、BOM、CRLF，深度 64 与 65，多顶层值，根键名去重，以及与整份解析一致的结构、首错位置和字节数。管道核对非法编码、后到坏字节及关闭前的逐行结果。常规大数组与单一长值分别测量。[长输入单测](../../xutils-dotnet/tests/Jsoncheck.Tests/LongInputTests.cs) 对 4 MiB 字符串值、数字、短键后空白检查线程分配，夹具在测量前生成，512 KiB 预算给读取、解析和诊断保留八个窗口大小的空间，不涵盖进程、根键集合或完整模型。

## v0.14.1 响应文件路径与展开限制

Unix 由系统按原路径顺序打开 `@jump/../args.rsp`。链接目录与 `..` 不能提前相消，普通文件后接 `/../` 也不会退回同名文件。Windows 沿用系统完整路径规则。只在一次解析内按区分大小写的路径缓存成功读取的内容。Unix 合并中间的 `.` 和重复分隔符，保留 `..`，不同链接拼写可能分别读取。嵌套路径仍相对进程工作目录，保留 System.CommandLine 逐行分词、引号、整行注释和 BOM 识别。

每次调用最多累计读取和展开 8 MiB 文件字节、65,536 个文件内分词、4,096 次响应文件引用。字节包括 BOM 和注释，分词包括嵌套的 `@文件`。顶层、空文件和缓存命中都按次计入引用，重复展开也重计相应字节和分词。三项分别限制长行、密集短参数和空文件反复引用，仍允许两次引用同一条 1,500 层的普通短路径链。超限按用法错误返回 2。`--` 后以 `@` 开头的命令行参数仍是要检查的 JSON 文件路径。

## v0.14.0 检查批量记录数和字符串内容

```json
{"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status","string:/msg"],"min_records":1,"non_empty":["/msg"],"enums":{"/service":["api","web"]}}
```

在下节的 `--rules` 文件中按需添加以下字段。旧文件、内联检查及逐行输出除版本号外保持原样。新文件需 0.14.0 及以上，旧程序因未知键返回 3。没有新增命令行参数或补全候选。

- `min_records` 接受 0 至 9223372036854775807 的十进制整数，不用小数或指数。合计所有输入的物理记录，包括空行、坏编码和语法错误行。空文件为零条，文件错误及中断残片不计。仅启用时报告 `result.min_records_met` 布尔值。未达到最低记录数时整批失败（1，`quality_failed`），不增加失败行、样本或省略数。混合错误仍取最大退出码。
- `non_empty` 是不重复的指针数组。只拒绝长度为零的字符串，保留空格。`enums` 是以指针为键的对象，值为至少含一项的字符串数组。解码后按 Ordinal 去重检查和匹配，区分大小写，不规范化 Unicode，空串可以是枚举成员。两项都只引用 `assertions` 里显式声明为 `string:` 的指针，写原指针（根为 `""`），不带类型前缀。引用未声明、仅检查存在或类型不同的指针均属规则错误。通过已解析的指针表匹配，沿用转义和段数限制。规则仍限 64 KiB。文件格式由[规则 Schema](../schemas/jsoncheck-rules.schema.json)约束，跨字段引用、整数词法和重复成员另由程序核对。
- 在同一棵断言树上执行。前置检查失败不求值。每个指针依次判缺失或重名歧义、类型（含 null）、空串、枚举，取首个失败原因。命中的实际类型照常计数。启用对应规则时才输出指针计数 `empty_strings`、`enum_mismatches`，样本码分别为 `empty_string`、`enum_mismatch`。多个指针分别计问题，整行只计一次 `invalid` 和 `assertion_failures`。例如上例遇到 `{"service":"API","status":200,"msg":""}`，两项各失败一次，返回 1。任何报告均不列阈值、候选值或实际值。读取新报告时请检查退出码或 `ok`，零条失败记录也可能未达到最低记录数。
- 对照 PowerShell 7.7.0 的 `Test-Json -Json $data -Schema $schema`，用单个数组的 `minItems: 1`、对象的 `required`、字符串的 `minLength: 1` 和 `enum` 实测。空数组、缺少必填键、null、空串和大小写不符返回 False 并报错，单个空格通过长度检查。连续两份对象无法直接作为一份文档解析。这里按物理行流式计数并给出脱敏汇总，不支持通用 Schema 校验。验收覆盖跨文件、管道、空批、转义、同一行多错、超限、旧规则等价和读前拒绝。

## v0.13.0 复用 JSONL 质量规则

同一批字段条件只需保存一次。将下列 UTF-8 内容保存为 `rules.json`，输入仍由命令行提供。

```json
{"schema":"jsoncheck.rules.v1","assertions":["string:/service","number:/status"],"expect_type":"object","duplicate_keys":true}
```

```text
jsoncheck --input-format jsonl --quality --rules FILE [--sample-limit N] [--json] [-q] [-v] [--no-color] [FILE...]
```

- 仅在显式 JSONL 质量汇总中使用一次 `--rules`。它与 `--assert`、`--expect-type`、`--duplicate-keys` 互斥，无论文件里是否设置了对应字段。缺值、重复、混用或把规则路径写成 `-` 返回 2（`usage`）。规则文件名以减号开头时用相对路径（如 `./-rules.json`）。先检查用法，再完整读取规则，成功后才打开业务输入或读取 stdin。
- 只接受本地普通文件路径，不解析 URL、UNC 或设备路径。复用受控打开和句柄类型检查。按实际读取限制为 64 KiB（含可选的一个开头 UTF-8 BOM），多读至多一个字节判断超限。只接受严格 UTF-8 的单个 JSON 对象，深度上限 3（含枚举数组）。拒绝注释、尾逗号、尾随数据、无效 Unicode、重复成员（含转义后同名）、未知字段及错误类型。无包含、引用解析、表达式、命令或数据来源配置。
- [规则格式](../schemas/jsoncheck-rules.schema.json)的字段区分大小写。必填 `schema` 固定为 `jsoncheck.rules.v1`。必填 `assertions` 为按序排列的 1 至 256 个字符串，每项直接按原有 `--assert` 参数解析，含根指针和存在性检查。每个指针至多 64 段，JSON 解码后按 Ordinal 唯一，同一指针不能重复声明或指定多个类型。可选 `expect_type` 为原有六种小写类型之一，默认不检查根类型。可选 `duplicate_keys` 为布尔值，默认 false。这两项在断言前执行。根断言仍参与指针统计。
- 规则编码错误返回 3（`invalid_encoding`），结构、版本、断言、类型、指针或限额错误返回 3（`invalid_rules`）。非法路径及非普通文件为 3，缺失为 4，权限或读取失败为 5。失败仅给安全的类别提示，文本发往 stderr，`--json` 返回单个 `command=quality`、`ok=false`、`result=null` 的信封。有效规则生成相同的断言计划，沿用下文的报告、错误顺序、样本和资源限制。报告包含声明的指针，勿在指针里放秘密。
- 验收时对同一批文件与管道逐字比较两种调用的文本、JSON、静默结果和退出码。覆盖缺键、null、数字与字符串、重名歧义、根类型、混合错误与样本 0/100，坏规则必须在 stdin 仍开着且未提供数据时返回。

### 选择依据

[RFC 6901 §4](https://www.rfc-editor.org/rfc/rfc6901.html#section-4) 规定按段取值，重名成员不能唯一求值。沿用 `--assert number:/status`，对 `{"status":"503"}` 报类型不符，缺键和重名另计。[JSON Schema](https://json-schema.org/understanding-json-schema/reference/object) 的 `properties` 默认允许缺键，必需字段另用 `required` 声明。[Ajv CLI](https://github.com/ajv-validator/ajv-cli#validate-data) 用 `ajv validate -s schema.json -d data.json` 校验文档，默认报告是否符合模式及失败原因。这里需要按记录汇总已有判断，不扩展到通用 Schema 验证。[Kvx](kvx.md) 的 `kvx check --rules rules.json config.toml` 按配置键检查，规则格式错误为 3。沿用它的显式文件、严格解码和先验规则检查，字段定位仍用 JSON Pointer。

## v0.12.0 汇总 JSONL 数据质量

按行使用原有断言，用一份报告回答哪些记录有问题、哪些字段缺失或类型不符。参考 JSON Pointer 的 RFC 6901 语法，复用本工具的断言执行器。只统计用户声明的指针，不枚举输入中的所有字段，不推断 Schema。

```text
jsoncheck --input-format jsonl --quality [--assert [type:]pointer]... [--expect-type type] [--duplicate-keys] [--sample-limit N] [--json] [-q] [-v] [--no-color] [FILE...]
```

- 必须显式指定一次 `--input-format jsonl` 和一次 `--quality`。可重复指定 `--assert`，报告模式每个指针最多一次。未声明断言时统计根指针 `""`。只在报告模式接受一次 `--sample-limit`，默认 10，范围 0 至 100 的十进制整数，0 只留计数。与 `--baseline`、`--structure`、`--pointer`、`--get`、`--pretty`、`--sort-keys`、补全及手册互斥。混用、重名指针及样本上限错误返回 2，指针语法错误返回 3，均先于文件访问。现有逐行校验和基准比较的命令与输出保持。
- 省略文件或单独 `-` 读取标准输入，不混用。沿用 JSONL 的严格 UTF-8、LF/CRLF、末行无换行、空行及逐行 BOM 规则。文件和物理行均从 1 编号，换文件时行号重新开始。文件打开或读取失败只计一次输入错误，继续处理下一份，不把中断的残片计成记录。空输入产生一份零计数报告。记录、问题和类型计数使用 64 位整数。
- `--json` 仅输出一份 `command=quality` 的[报告](../schemas/jsoncheck-output.schema.json)。`records = valid + invalid`，`input_errors` 不计入记录。每条失败记录按先后次序只计入编码、语法、重名键、根类型或断言错误中的一类。语法、编码、启用的重名键及根类型检查通过后才求值指针，`pointers` 按声明顺序列出通过、缺失、歧义、类型不符次数及实际类型分布。找到的 JSON null 计入 null 类型。类型不符仍计实际类型。同一行多个断言失败只增加一条失败记录。
- `samples` 按文件、物理行、断言次序保留前 N 个问题。每项只有 `source_index`、`record_line`、`pointer` 和 `code`。输入错误的行号为 null，非断言问题的指针为 null。`omitted` 是未展示的问题数，可能大于失败行数。任何模式都不回显路径、字段值、原行、任意重名键或底层异常，`-v` 也不摘录。声明的指针仍可见。人类轨同源，`-q` 仅给 valid 或 invalid，JSON 优先。逐行释放输入，保留断言树、计数器和有限样本。仅涉及根类型时按块处理，其余按行保留完整模型。
- 全部通过返回 0，语法、重名、根类型或断言未通过返回 `quality_failed` / 1，无效编码和非法输入 3，缺文件 4，权限不足 5。合并取最大退出码，同级保留最先的错误码。已开始读输入后始终给汇总结果，参数错误无结果。标准输出失败仍返回 1。

## v0.11.0 按基准逐项比较结构

用一份普通 JSON 检查多份文档或逐行检查 JSONL 的结构。沿用 `diff` 的路径、类型、顺序和重名规则，保留两文件调用和单对象输出。根据仓库现有 `diff` 与 `--input-format jsonl` 的行为设计，不依据文件扩展名猜格式，不做 JSON Schema 推断、内容匹配或写回。

```sh
jsoncheck --baseline before.json first.json second.json --json
jsoncheck --baseline before.json --input-format jsonl --pointer /api rows.jsonl
```

- `jsoncheck --baseline BASE [--input-format json|jsonl] [--pointer POINTER] [--json] [-q] [-v] [--no-color] [FILE...]`。基准只读一次，必须是普通 JSON 文件且不能为 `-`。待查输入省略或单独 `-` 读标准输入，不能混合。默认每份是完整 JSON，可有文件头 UTF-8 BOM。显式 jsonl 使用原有 LF/CRLF 分帧，逐行禁 BOM，空行无效，空文件零条。上述三个带值选项各最多一次，不与 `--structure`、校验、取值、美化、离线文档选项混用。非法组合 2，指针语法错 3，均先于文件访问。
- 默认比较根。基准所选子树必须存在、无重名，失败只报告一次并停止。待查侧子树缺失视为 `missing`。逐项保留来源和行号，按输入顺序输出后释放当前文档，遇到坏记录、缺文件或无法读取仍继续后续项，不把中断后的残片当记录。默认显示来源、结构结论和路径类型，`-q` 每项一行 `equal`、`different` 或 `error`。`--json` 优先，输出 JSONL，无外包装。值和出错原行均不显示，键名、指针和文件路径仍可能敏感。
- 每行沿用 `diff` 结果和错误字段，`command=baseline`，信封增加 `source`（输入路径或 `-`）、`record_line`（JSONL 物理行号，从 1 开始，其他为 null）。例如 `{"tool":"jsoncheck","version":"0.14.0","command":"baseline","ok":true,"source":"first.json","record_line":null,"result":{"pointer":"","equal":true,"changes":[]},"error":null}`。调用错误没有来源时为 null。不同返回 1、`structure_mismatch`，保留 changes。无效比较输入 3，缺失 4，权限 5，错误保留来源并给出 `result=null`。取各项最大退出码，全部一致或无记录返回 0。标准输出失败按既有约定立即返回 1。见[输出 Schema](../schemas/jsoncheck-output.schema.json)。
- 按 .NET 10 的 UTF-8 解码边界处理 JSON 字符串和键，拒绝无法组成 Unicode 标量的孤立代理转义，报告 `invalid_json`，校验返回 1、比较返回 3。合法代理对和字面反斜线不变，非法 UTF-8 字节优先。流式校验累计字节、根数组长度及诊断行列改用 64 位，普通 JSON 字节数仍不含 BOM，单个词法单元、DOM 文档和单行仍受内存及数组上限影响。
- 结构比较递归时按解码键序合并两侧成员，仅在发现变化时构造路径字符串，保留双 DOM 和结果集。基准只保留一份 DOM 和当次待查文档。无新依赖。Windows/Linux x64 验收覆盖大计数、分块和异常 Unicode、双轨、逐项恢复、脱敏、补全、实物 smoke 和宽对象及深数组的分配对照。

### 结构比较分配对照

Windows x64，SDK 10.0.115、运行时 10.0.15 Release。用 `StructureAllocationTests` 在同一进程对照 v0.10.0 的 `StructureDiff`，先试算一次，再以 `GC.GetAllocatedBytesForCurrentThread` 测一次已解析 DOM 比较。两份一万属性的键序相反、值不同但结构相同，线程分配从 4,247,480 降到 1,121,168 字节。一万个四层嵌套单元素数组从 2,078,472 降到 1,120 字节。均返回一致和空变化集。仅度量比较步骤的托管分配，不含解析、序列化、磁盘或进程峰值。

## v0.10.0 比较结构与大文档校验

`jsoncheck diff before.json after.json --structure [--pointer /api] [--json | -q] [-v] [--no-color]` 只比较两份普通 JSON 文件。以配置升级为例，类似 diff 的脚本判定，忽略排版、对象成员顺序和标量取值，直接报告变化的路径与类型。与按文本逐行比较相比，这能区分属性缺失和取值为 null。键名可能包含敏感信息，路径会显示，不显示原始值或出错行，即使启用详细输出也如此。无写回、补丁、数组主键匹配、JSON Schema 推断或 JSONL 配对。

- 以首个位置参数 `diff` 加一次 `--structure` 显式进入比较。未带新选项时 `diff` 仍按文件处理，已有多文件和响应文件调用不变。物理 `--` 仅引入字面文件。比较要求两个路径，均不能是 `-`。可带通用输出选项，`--json` 优先于 `-q`。不与校验、输入格式或离线工件选项混用。用法错误 2。
- 可用一次 `--pointer` 选择两侧同一 RFC 6901 子树，默认空指针指根。指针语法错误在打开前拒绝。路径单侧缺失报告该子树一项变化，两侧都缺失为 `pointer_not_found`。路径引用的重名键为 `ambiguous_pointer`。所选子树内任何对象有解码后重名键均为 `duplicate_keys`，包括未配对的子树。无关子树的重名键不参与。严格 UTF-8、BOM、语法、深度及文件句柄规则沿用普通 JSON。先读取旧文件再读新文件，失败停止。语法错误 `invalid_json`、无效输入和上述指针或重名错误均返回 3，路径和读取错误沿用 3/4/5。
- 对象按解码键名 Ordinal 排序，数组按从零起的下标对应，按深度优先报告。缺失、新增或类型变化仅报告最上层变化，停止比较该分支。类型仍为六种，布尔值同型。人类轨显示结论和变化路径（JSON 字符串形式），`-q` 只给 `equal` 或 `different`。
- 单份 JSON 报告的 `command` 为 `diff`。相同返回 0、`ok=true`、`error=null`。不同返回 1、`ok=false`、`error.code=structure_mismatch`。两者均给出 `result={pointer,equal,changes}`。每项变化包含绝对 `pointer`、`kind`（`missing`、`added` 或 `type_changed`）与 `before_type`、`after_type`。缺侧为 JSON null，实际 null 节点的类型为字符串 `"null"`。无法比较时 `result=null`。比较与校验的机器契约见[输出 Schema](../schemas/jsoncheck-output.schema.json)。

v0.10 的普通校验开始使用 Utf8JsonReader 分块读取，当时保留未完成的单个词法单元和根对象去重键名，详细摘录仍需整份输入。当前长值和错误行的处理见文首。多条断言按解码后的共同路径分组，每个相关对象只扫描一次，按原始下标回填，重名歧义传播到所有后代。用 `python xutils-dotnet/tests/Jsoncheck.Tests/benchmark_inputs.py <新目录>` 生成 10 和 100 MiB 样本、十万属性对象及单条和 128 条断言场景，按目录内 `cases.json` 的参数和预期分开测量，验收覆盖边界分块、诊断位置、嵌套深度、断言顺序和语义等价。

## v0.9.0 一次检查多个节点

在同一份文档或同一条 JSONL 记录中逐项检查节点是否存在、类型是否符合预期。命令行按输入顺序列出全部断言结果，便于一次定位多处配置错误。只读，沿用 RFC 6901 和现有六种类型，未启用时保留原有结果结构。输出契约见[随附的 JSON Schema](../schemas/jsoncheck-output.schema.json)。

## v0.8.2 日常帮助

前置校验和取值示例，说明输入文件和管道条件。前 15 行提供首条实际调用，完整参数继续可查。原有命令、数据输出和退出码不变。

## v0.8.1 兼容补丁

普通文件重定向及双流合写保留实际写入顺序。

## 1. 一句话定位

jsoncheck 可比较两份 JSON 的结构，或校验一份或多份 JSON 文档的语法与基本结构（文件或 stdin），并在失败时报告错误位置；可选断言**原文档根类型**或**多个节点的存在与类型**、只读美化打印（可按键名排序）、重复对象键报告，以及按 RFC 6901 JSON Pointer **只读取**节点。引用当前对象中不唯一的成员时求值失败，不返回最后值。显式 `--input-format jsonl` 时按 JSON Lines 逐条校验，默认仍是整份 JSON。**只校验/只读取出、不写回、不是 jq**；不做任意查询语言，也不做 schema 生态全家桶。JSON 语法仍由官方 `System.Text.Json` 解析。

### 1.1 标准与实现边界

- **JSON 语法采用 RFC 8259**，由 .NET 10 官方 `System.Text.Json` 的 JsonDocument 或 Utf8JsonReader 解析；不是手写简化 JSON 语法。美化用 `Utf8JsonWriter`，重复键扫描用 `Utf8JsonReader`
- JSON Schema 是描述属性、类型、范围等约束的另一套规范，不是 JSON 的小版本。未实现 Schema 不等于 JSON 语法被裁剪；将来若批准 Schema 能力，须明确草案版本并评估成熟、AOT 兼容的实现，不自造关键词子集冒称完整支持
- JSON Pointer 以 RFC 6901 为依据，当前 `JsonPointer` 是基于 `JsonElement` 的自有解析/求值适配；结构计数、排序和错误编排也是项目代码。这与重新实现 JSON 解析器不同。引用当前对象中不唯一的成员时按 [RFC 6901 §4](https://www.rfc-editor.org/rfc/rfc6901.html#section-4) 求值失败（`ambiguous_pointer` / 1）；v0.6.0 沿用 `TryGetProperty` 取最后值的偏差已由 v0.6.1 修正
- 当前严格 UTF-8，接受前导 UTF-8 BOM，禁注释与尾逗号；64 层解析深度及 DOM 模式整份读入内存是**实现限制**，不是 JSON 标准的新语法。依赖官方库并不等于已经完成所有标准符合性认证
- 多文件 `--json` 的 **JSONL 是输出形式**。v0.7 另增显式 `--input-format jsonl` 作为**输入**记录分帧；不按扩展名或内容猜测，默认 `json` 仍是一份 RFC 8259 文档。JSONC 是扩展方言，不能作为含糊的“JSON 小版本”混入任一模式
- v0.7 交付 JSON Lines 输入的完整校验流程后即完成并进入维护。Schema、JSONC、写回仍是后续候选，不是认定 v0.7 未完成的依据。已确认的标准偏差按缺陷处理，不借“未来候选”回避

## 2. 命令面

```
jsoncheck [options] [file...]
jsoncheck diff before.json after.json --structure [--pointer <pointer>] [options]
```

平坦校验入口另支持 `--baseline` 和 `--quality`，见文首。两文件结构比较单独使用显式 diff 动作，通过 --structure 与同名路径消歧，详见 v0.10.0。

### 2.0 版本分期

| 阶段 | 能力 | 说明 |
|------|------|------|
| v0.1（已发布） | 单文档 RFC 8259 语法校验、错误行列定位、根类型/深度/根成员计数、文件或 stdin、双轨输出 | 最小可用集 |
| v0.2（已发布） | `--pretty` 只读美化打印到 stdout；`--duplicate-keys` 重复对象键报告 | 已发布 `jsoncheck-v0.2.0` |
| v0.3（已发布） | ≥2 个路径位置参数：逐份校验；人类轨每文件一行摘要；`--json` 为 JSONL（每文件一个完整 envelope，禁止包成数组）；最终退出码取各文件最大值 | 已发布 `jsoncheck-v0.3.0` |
| v0.4（已发布） | `--get <pointer>`：按 RFC 6901 从**单文档**取出节点；人类轨打印该节点的**紧凑 JSON**；`--json` 时 `result.get` 为同源 JSON 值 | 已发布 `jsoncheck-v0.4.0`（本补丁不覆盖） |
| v0.4.1（已发布） | 无新 flag。空路径与 stdin 非法字节回到契约退出码；当前平台非法路径与 Windows 设备冒号别名为 `invalid_path` / **3** | 已发布 `jsoncheck-v0.4.1`（本补丁不覆盖） |
| v0.4.2（已发布） | 无新 flag。目录、FIFO、socket、设备等非普通文件，以及指向它们的符号链接，在可能阻塞的打开之前拒绝为 `not_a_file` / **3** | 已发布 `jsoncheck-v0.4.2`（本版不覆盖） |
| v0.5（已发布） | `--expect-type <type>`：断言**原文档根**类型，只接受 `object` \| `array` \| `string` \| `number` \| `boolean` \| `null` | 已发布 `jsoncheck-v0.5.0`（本版不覆盖） |
| v0.6（已发布） | `--sort-keys`：仅与 `--pretty` 同用，递归按解码后键名 Ordinal **稳定**排序对象成员后美化打印；数组不重排 | 已发布 `jsoncheck-v0.6.0`。该版 `--get` 对重复成员取最后值，是已知标准偏差，由 v0.6.1 纠正 |
| v0.6.1（已发布） | 无新 flag。`--get` 逐段求值时，当前对象里被引用的解码成员名不唯一则失败（`ambiguous_pointer` / **1**），不再返回最后值 | 已发布 `jsoncheck-v0.6.1` |
| v0.7（已发布） | `--input-format json` \| `jsonl`（默认 `json`）。`jsonl` 按原始字节 LF 分帧，逐条校验、取值、报错并继续；增量读、逐条写出。不改默认 JSON 模式的行为，只升版本号 | 见下文；不引入 Schema |
| v0.9 | `--assert` 可重复，按 Pointer 检查存在与类型 | 见 §2.2 和 §4.2 |
| v0.10 | 结构对比、分块校验和多断言优化 | 见文首 |
| v0.11 | 逐项与指定基准比较 | 见文首 |
| v0.12 | 汇总 JSONL 质量 | 见文首 |
| v0.13 | 复用本地质量规则 | 见文首 |
| v0.14 | 按批检查记录数、按指针检查非空字符串和枚举 | 见文首 |
| 后续候选（未批准） | `--set`、JSON Schema、写回、规范化签名 | 明确非目标，见 §6 |

v0.4 兼容：不传 `--get` 时，单文件、stdin、多文件、`--pretty`、`--duplicate-keys` 的行为与 v0.3 一致（除 envelope / `--version` 的 `version` 升为 `0.4.0`）。重复键**不报告、不当失败**，除非显式 `--duplicate-keys`。`properties` / `property_count` 计唯一键。`--pretty` 与 `--get` 均仅作用于**单文档**。

**v0.4.1 稳定化**：已发布的 `jsoncheck-v0.4.0` 把当前平台拒绝的路径语法误报为 `permission_denied` / **5**。这违反 [conventions §2](../conventions.md)：路径非法是输入无效 **3**，权限不足才是 **5**。本补丁按**当前平台**识别非法路径，返回 `invalid_path` / **3**；空路径与 stdin 非法字节回到契约退出码。兼容性影响：Windows 上依赖 `foo|bar.json`、`NUL`、`nul.json`、`NUL:`、`CON:`、`COM1:`、`\\.\NUL` 等退出 **4** 或 **5** 的脚本会变为 **3**。盘符冒号（`C:\...`、`C:file.json`）不变。Unix 上这些字符串可以是普通文件名，本纠错不把它们改成 3：文件不存在仍为 **4**，存在且内容合法仍为 **0**。无权读取与文件被占用仍为 **5**。其它 `IOException` 不改判为 3。envelope / `-V` 为 `0.4.1`。不覆盖 `jsoncheck-v0.4.0`。不扩命令面，不做写回。

**v0.4.2 稳定化**：无新 flag。v0.4.1 及更早只把带目录位的路径拒绝为 `not_a_file`，FIFO、socket、字符/块设备等仍会进入读取；对 FIFO 的打开可能一直阻塞。本补丁在可能阻塞的打开之前做非阻塞类型探测：Unix 用跟随符号链接的 `stat`，要求普通文件（`S_ISREG`）；Windows 用只读属性的 overlapped 打开，要求 `FILE_TYPE_DISK` 且不是目录或设备。探测先取完整路径；长度达到 260 时加上 `\\?\` 前缀（UNC 为 `\\?\UNC\`），因此未启用长路径策略时，超过 `MAX_PATH` 的合法普通文件仍成功。直接路径和符号链接目标都覆盖。指向普通文件的符号链接仍读取目标。缺失、权限、非法路径、Windows 设备名拒绝、显式 stdin、原始字节严格 UTF-8 与 v0.4.1 相同。envelope / `-V` 为 `0.4.2`。不覆盖 `jsoncheck-v0.4.1`。不扩命令面，不做写回。

**v0.5 根类型断言**：新增 `--expect-type`。不传该 flag 时，除 envelope / `-V` 的 `version` 升为 `0.5.0` 外，单文件、stdin、多文件、`--pretty`、`--duplicate-keys`、`--get` 与 v0.4.2 一致。类型断言发生在语法与重复键检查之后、`--get` 之前，比较的是**原文档根**，不是取出的节点。类型不符是结果为否（退出 **1** / `type_mismatch`），保留真实 `root_kind`、结构计数、`depth`、`bytes`，不编造 `line` / `column`。多文件人类轨在失败结果没有行列时不再打印空的 `line=` / `column=`；v0.4.2 已有的语法失败与重复键失败都带行列，那些行的文本不变。

**v0.6 按键排序**：新增 `--sort-keys`，只修饰 `--pretty` 的输出。不传该 flag 时，除 envelope / `-V` 的 `version` 升为 `0.6.0` 外，全部行为与 v0.5 一致。`--sort-keys` 必须与 `--pretty` 同用，仍仅单文档；缺 `--pretty`、与 ≥2 个路径同现、与 `--get` 同现 → 退出 **2**，读取前拒绝。排序只改变 `pretty` 文本里对象成员的写出顺序，不改变校验结果、结构计数、错误优先级与退出码；不写回、不新增 envelope 字段。

**v0.6.1 JSON Pointer 非唯一成员**：无新 flag，不替换 JSON 解析器，也不把“文档里出现重复键”改成默认语法失败。v0.6.0 及更早的 `JsonPointer` 对对象直接调用 `JsonElement.TryGetProperty`，`{"a":1,"a":2}` 配 `--get /a` 成功并返回 **2**。这不符合 [RFC 6901 §4](https://www.rfc-editor.org/rfc/rfc6901.html#section-4)：被引用的成员名在当前对象中不唯一时，求值失败。本修复只在逐 token 下钻时统计**当前对象里被引用的那个解码名**（Ordinal，含 JSON `\u` 解码与 `~0`/`~1` 解码之后）。出现多次则退出 **1**、`error.code="ambiguous_pointer"`；`result.valid=false`，保留 `source`、真实结构统计和已经设置的 `expected_type`，省略 `get`，`line` / `column` 为 null。人类轨与机器轨共用这条失败结果：默认摘要说明成员不唯一，`-q` 只有 `invalid`，不输出任一候选值，也不写成 `not_found` 或 `invalid_pointer`。路径没经过的重复键不影响求值；空 pointer 返回整份文档，不主动拒绝其中的重复键。`--duplicate-keys` 仍是显式的全篇检查。优先级不变：JSON 语法 → 显式重复键检查 → 根类型断言 → pointer 语法 → 逐段求值。空成员名、`~0`/`~1`、Unicode 精确匹配、数组索引、缺失路径、JSON null 与空 pointer 的其它行为保持不变。envelope / `-V` 为 `0.6.1`。不覆盖 `jsoncheck-v0.6.0`。

**破坏性**：相对 v0.6.0 **有**一处行为变化。依赖歧义路径“最后值”的脚本现在失败：例如 `{"a":1,"a":2}` 与 `--get /a` 从退出 **0**、取到 `2`，变为退出 **1**、`ambiguous_pointer`，且不返回 `1` 或 `2`。这不是无行为变化的补丁。不传 `--get` 时，单文件、stdin、多文件、`--pretty`、`--sort-keys`、`--duplicate-keys`、`--expect-type` 与 v0.6.0 一致（除 envelope / `-V` 的 `version` 升为 `0.6.1`）。未打开 `--duplicate-keys` 时，重复键本身仍然是合法 JSON。相对 v0.5，除上述 Pointer 求值与版本号外无其它行为变化。相对 v0.4.2，另有“无行列时不印空 `line=` / `column=`”。相对 v0.3 仅版本号与自 v0.4 起的 `--get` 行为不同。v0.2 把多余位置参数视为用法错误（退出 **2**）；自 v0.3 起 ≥2 个路径视为多文件汇总。单路径后若再跟未知 flag，仍是用法错误。

**v0.7 JSON Lines 输入**：新增 `--input-format`。不传该 flag，或显式 `json` 时，除 envelope / `-V` 的 `version` 升为 `0.7.0` 外，保持 v0.6.1 的全部行为：前导 BOM 仍剥离，stdin 仍整份读入，多文件输出形态、Pointer 错误优先级与字段集合不变，**不出现** `record_line`。`jsonl` 是另一种输入分帧，不是默认，也不按扩展名或首个非空白字节猜测。相对 v0.6.1，已有调用只有版本号变化。

`jsonl` 在原始字节上以 LF 分记录，接受 CRLF；CRLF 里那个终止 CR 不属于记录内容。末条没有 LF 也处理。文件或流末尾的一个 LF 只结束上一条，不另造空记录。空文件、空 stdin 是零条记录。逐行模式退出 **0**，stdout 无输出。质量汇总见文首。每条记录必须是一个完整 RFC 8259 值（对象、数组或标量）。内容为空的行，以及只有 JSON 空白、没有值的行，都是 `invalid_json` / **1**。连续空行各自失败并继续。

记录按严格 UTF-8 检查，不允许记录前导 BOM。先做严格解码：非法 UTF-8 为 `invalid_encoding` / **3**，不把字节替换成 U+FFFD。解码通过但以 EF BB BF 开头时，按 `invalid_json` / **1** 拒绝，**不**走既有剥 BOM 路径。坏记录不阻止下一条。文件按 argv 顺序，记录按物理行顺序；同一路径出现多次就各读一次，`record_line` 在每个路径实例内从 1 重新计数。省略路径或单独 `-` 仍是 stdin；`-` 与其它路径混用仍是 **2**。

读取是增量的。凑齐一条就写出并 flush，不等待整个文件或 stdin EOF。普通校验会按块处理同一条记录。需要完整模型时才将单条记录放进内存后交给 `System.Text.Json`。不保留全部输入，也不缓存全部报告。

`--duplicate-keys`、`--expect-type`、`--get` 对每条记录独立生效，顺序仍是：重复键 → 根类型 → Pointer 求值。歧义成员、缺失节点与 JSON `null` 的区别保持不变。只有 `jsonl` 允许 `--get` 面对多条记录和多个文件。该模式在读取前用与 `JsonPointer.TryParse` 相同的规则检查 Pointer 语法；非法则退出 **3** / `invalid_pointer`，不打开路径、不读 stdin。`json` 模式仍在该文档通过语法、重复键和根类型之后才检查 Pointer 语法。

`jsonl` 与 `--pretty` 或 `--sort-keys` 同现 → **2**，读取前拒绝，不输出跨行美化正文。`--sort-keys` 即使同时带了 `--pretty` 也拒绝。

`--json` 时每条记录一行完整 compact envelope，不包数组，不追加汇总 envelope。`result` 沿用 `CheckResult`，并多一个只在 `jsonl` 出现的 `record_line`：该路径实例内从 1 开始的物理行号，64 位计数，JSON 数字。`source` 仍是原路径或 `-`。`line` / `column` 以及 `duplicates` 里的位置是**记录内**坐标。`bytes` 是该记录原始内容的字节数，不含 LF，也不含 CRLF 的 CR。记录级非法编码仍有 `source`、`record_line`、`bytes` 和 `valid=false`；`root_kind`、计数、`depth`、`line`、`column` 为 null，不编造位置。

人类轨默认每条记录一行：状态词、`source`、`record_line`。失败且有记录内行列时再写 `line` / `column` 和消息；没有行列时不印空的 `line=` / `column=`，只保留消息。`-q` 每条一个 `valid` 或 `invalid`。`--get` 成功时按既有语义打印该节点的紧凑 JSON（`-q` 成功同样如此）；失败时打印该记录的失败行，不打印候选值。稳定机器消费用 `--json`。`-v` 的摘录只写 stderr，且只在已有记录内行列时取该记录的严格 UTF-8 文本；非法字节不送进会再次抛错的严格解码。

路径、类型、打开失败沿用既有退出码。单路径在写出任何记录之前失败时，通道与 `json` 模式的单文件失败相同（人类轨 stderr，`--json` 一个 `result=null` envelope）。已经写出过记录，或还有其它路径时，追加一条文件级错误并继续其余路径：人类轨 `error  <source>  <code>`，`--json` 的 `result` 为 null，错误消息带 source。读取中途 I/O 失败时，未读完的缓冲不当作一条 JSON；按与其它读取 `IOException` 相同的 `permission_denied` / **5** 记一条文件级错误，保留已经写出的记录，然后继续其它路径。

正常结束时退出码取各记录与各文件级结果的最大值。stdout 写失败（包括管道被对端关闭）立即停止，退出 **1**，`error.code` 概念为 `io_error`；不再往已坏的 stdout 写 envelope。能写 stderr 时只写一行说明。

envelope / `-V` 为 `0.7.0`。不覆盖 `jsoncheck-v0.6.1`。

后续扩展**不得**把 jsoncheck 做成 jq 替代品。`--get` 只做 JSON Pointer 取值，不是查询语言。改写若将来出现，必须保持只读默认、修改操作带 `--dry-run`。本版**不做写回**。

### 2.1 全局 flag（继承全局契约）

| Flag | 说明 |
|------|------|
| `--json` | 机器轨输出（见 §4）。`json` 模式：单文件 / stdin 仍是**一个** envelope；≥2 个路径为每文件一行完整 envelope。`jsonl` 模式：每条记录一行完整 envelope。逐项检查不包成数组。显式 `--quality` 单独输出一份汇总 |
| `-q, --quiet` | 质量汇总只给整批一个有效性结论。普通检查只输出结果本身：`json` 模式单文件人类轨仅一行 `valid` 或 `invalid`；多文件每文件一行 `valid` / `invalid` / `error`（顺序与参数一致）。`jsonl` 模式每条记录一行 `valid` / `invalid`（文件级失败仍是 `error`）。与 `--pretty` 同现时 **-q 优先**。与 `--get` 同现且取出成功时，结果本身就是该节点的紧凑 JSON（与未开 `-q` 的人类轨相同）；取出失败时仍为一词 `invalid`。与 `-v` 同现时不追加 stderr 摘录。与 `--json` 同现时仍输出 envelope（机器轨优先） |
| `-v, --verbose` | 质量汇总不输出摘录。普通检查详细模式（说明一律写 stderr）：校验失败时追加出错行摘录与 `^` 指针（多文件则每个失败文件各一份）。`^` 按 1-based UTF-8 字节列放置，不是终端显示列。`-q` 优先，此时不追加摘录 |
| `--no-color` | 禁用颜色（同时尊重 `NO_COLOR` 与非 TTY） |
| `-h, --help` / `-V, --version` | 帮助 / 版本 |

本工具无修改系统状态的操作，故不提供 `--dry-run`。写回若将来出现，必须带 `--dry-run`；本版不做写回。

工具专有选项：

| Flag | 默认 | 说明 |
|------|------|------|
| `--rules FILE` | 关 | 只在 JSONL 质量汇总中从一个文件读取断言与前置检查，见文首 |
| `--quality` | 关 | 显式 JSONL 输入可按指针统计质量，详见文首 |
| `--sample-limit N` | 10 | 仅用于质量报告。样本上限为 0 至 100 |
| `--input-format <format>` | `json` | `json`：一份 RFC 8259 文档（v0.6.1 行为）。`jsonl`：JSON Lines，按 LF 分帧后逐条校验。只接受这两个小写单词。缺值、其它字符串（含大小写不符）、重复指定 → 退出 **2**，读取前拒绝。不按扩展名或内容自动选择 |
| `--pretty` | 关 | **仅 `json` 模式的单文档**。语法通过后把**重序列化**的美化 JSON 打到 stdout（2 空格缩进、LF、末尾换行）。不改文件。`--json` 时写入 `result.pretty`，stdout 仍是 envelope。与 ≥2 个路径同现 → 退出 **2**。与 `--get` 同现 → 退出 **2**（fail-fast，不读文件、不校验、不 get）。与 `--input-format jsonl` 同现 → 退出 **2** |
| `--sort-keys` | 关 | **必须与 `--pretty` 同用**，仍仅 `json` 模式的单文档。美化输出前递归按**解码后键名** Ordinal 稳定排序对象成员；同名键保持原文先后且全部保留；数组元素不重排（数组内的对象照样排序）；标量不变。人类轨与 `result.pretty` 同源。缺 `--pretty`、与 ≥2 个路径同现、与 `--get` 同现 → 退出 **2**，读取前拒绝。与 `--input-format jsonl` 同现 → 退出 **2**（即使同时有 `--pretty`）。只读，不写回，不是规范化签名 |
| `--duplicate-keys` | 关 | 在语法通过后再扫描重复对象键；发现则该文件（`jsonl` 时为该记录）退出 **1**（`error.code="duplicate_keys"`）。未开本 flag 时不报告、不当失败。多文件时对每份分别扫描；`jsonl` 时对每条记录分别扫描。与 `--get` 可同用：重复键失败则不 get |
| `--assert <[type:]pointer>` | 关 | 每次一条，可重复。支持单文档、多个文件及 JSONL，不能与 `--get`、`--pretty`、`--sort-keys` 同用 |
| `--get <pointer>` | 关 | `json` 模式**仅单文档**。`jsonl` 模式可用于多条记录和多个文件，并在读取前拒绝非法 Pointer 语法（**3**）。语法（及可选重复键、可选根类型断言）通过后，按 RFC 6901 JSON Pointer 取出节点。当前对象中被引用的解码成员名出现多次 → 退出 **1**（`ambiguous_pointer`），不返回任一候选值。人类轨在命中时打印该节点的**紧凑 JSON**（重序列化、无缩进、末尾 LF）；`--json` 时 `result.get` 为同源 JSON 值（不是字符串）。`json` 模式与 ≥2 个路径同现 → 退出 **2**。缺省参数值（只写 `--get` 不给 pointer）→ 退出 **2** |
| `--expect-type <type>` | 关 | 断言**原文档根**类型。只接受小写 `object`、`array`、`string`、`number`、`boolean`、`null`。JSON `true` 与 `false` 都是 `boolean`。缺值、非法值（含大小写不符、`true`/`false` 当作类型名）、重复指定 → 退出 **2**，**读取前拒绝**。参数字符串 `null` 是合法类型，与未传本 flag 不同。可与单文档 `--pretty` 或 `--get` **分别**组合；不放宽 `--pretty`/`--get` 互斥，也不放宽二者的单文档限制。多文件逐份断言 |

`--pretty` 与 `--duplicate-keys` 可在**单文档**同时使用：语法失败时两者都不产出；重复键失败时人类轨输出重复键报告（不打印美化 JSON），机器轨可同时带 `duplicates` 与 `pretty`（`pretty` 按 JsonDocument 枚举，**保留**重复键）。多文件禁止 `--pretty`，但允许 `--duplicate-keys`。`--get` 禁止与 `--pretty` 同现，禁止与多文件同现。`--expect-type` 允许与多文件同现，也允许与单文档 `--pretty` 或 `--get` 分别同现。`--sort-keys` 只在单文档 `--pretty` 下合法，可再叠加 `--duplicate-keys` 与 `--expect-type`，规则与 `--pretty` 相同。

### 2.2 参数与行为

#### `[file...]` — 待校验的 JSON 文档

读取一份或多份完整 JSON 值（object / array / string / number / boolean / null），做 RFC 8259 严格解析，并统计基本结构。

```bash
jsoncheck config.json          # 校验文件中的 JSON
jsoncheck --json -             # 从 stdin 读取并输出 envelope
jsoncheck --pretty config.json # 只读美化打印到 stdout
jsoncheck --duplicate-keys dup.json  # 报告重复对象键
jsoncheck a.json b.json        # 逐份校验两份 JSON
jsoncheck good.json bad.json   # 一份非法则最终退出 1
jsoncheck --get /a/b           # 从 stdin 取出 /a/b（如 {"a":{"b":1}} → 1）
jsoncheck --expect-type object config.json  # 断言根类型为 object
jsoncheck --pretty --sort-keys config.json  # 按键名排序后美化打印
jsoncheck --input-format jsonl events.jsonl  # 逐条校验 JSON Lines
jsoncheck --input-format jsonl --get /ok -   # 从每条记录取出 /ok
```

输入来源：

- 给出一个路径：按文件读取；Windows 上路径同时接受 `/` 与 `\`。人类轨与 `--json` 形态与 v0.2 相同（完整摘要块 / 单个 envelope）
- 给出 ≥2 个路径：**多文件汇总**（见下「多文件」）。每个路径独立读取、独立校验
- 参数为单独 `-`，或**省略**全部 `file`：`json` 模式从 stdin 读取**整个流**作为一份文档。stdin 不按控制台代码页解码，也不用替换字符掩盖非法字节：用会抛错的 UTF-8 读入，非法序列为 `invalid_encoding` / **3**；合法文本再按 UTF-8 交给校验（前导 BOM 仍会剥离）。文件路径则直接读原始字节后做同一检查。`jsonl` 模式改为原始字节增量分帧，见 §2.0 v0.7
- **显式空字符串或仅空白的路径不是 stdin** → `invalid_path` / 退出码 **3**。只有省略全部路径，或参数恰好是单独 `-`，才读 stdin
- **`-` 不得与其它路径混用** → 退出码 **2**（含 `jsoncheck - a.json` 与 `jsoncheck - -`）
- 以 `-` 开头且不是单独 `-` 的参数视为未知 flag（避免 `--no-such-flag` 被当成文件名）；真实文件名以 `-` 开头时可写 `./-file`，或放在物理 `--` 后；`--` 后的 `@名称` 也原样作为文件路径，不交给响应文件展开

解析规则（v0.1 定稿，v0.2 / v0.3 / v0.4 沿用）：

- 编码：输入按 **UTF-8** 处理；UTF-8 BOM 可接受并剥离后再解析
- 注释、尾随逗号、JSONC、多份顶层值、NDJSON：一律视为语法失败
- 重复对象键：RFC 8259 未禁止；**不传 `--duplicate-keys` 时不报告、不当失败**（与 v0.1 相同）。`properties` 计唯一键；`--pretty` 按枚举保留重复键
- 嵌套深度上限跟随 `JsonDocument` 默认 **64**：64 层容器可以解析，`depth` 为 64；第 65 层视为语法/结构失败（退出码 1）。不另设字节数或文件大小上限
- 具体读取模式见文首。普通校验按块读取，完整模型按文档或记录保留输入

成功时人类轨（默认，无 `--pretty`，无 `--get`，**单文档**）输出结构摘要，字段来自同一 `CheckResult`：

```
valid
source     config.json
root_kind  object
properties 18
depth      2
bytes      1234
```

- `root_kind`：`object` / `array` / `string` / `number` / `boolean` / `null`
- `properties`：仅根为 object 时输出，值为根对象直接属性的**唯一键**个数（Ordinal；重复键只计一次）
- `elements`：仅根为 array 时输出，值为根数组直接元素个数
- `depth`：最大嵌套深度。标量与空容器为 **1**；`{"a":1}` 为 **2**；`[[]]` 为 **2**
- `bytes`：去掉 UTF-8 BOM 后的字节数
- `source`：文件路径原样回显，stdin 为 `-`

语法失败时人类轨 stdout（检查结果，不是提示；**单文档**）：

```
invalid
source     config.json
line       14
column     9
message    ...
```

- `line` / `column` 均为 **1-based**；`column` 是该行内的 **UTF-8 字节偏移**（不是显示列、不是码点列）
- `message` 来自解析器（System.Text.Json），不另造一套诊断文案
- 退出码 **1**（操作已执行，结果为否）
- `-v` 时在 stderr 追加出错行摘录与 `^` 指针；无色时信息不丢失
- `-q` 时 stdout 仅 `invalid`（或成功时仅 `valid`），不输出摘要块，也不输出美化 JSON。`--get` 取出成功时除外（见 `--get`）

失败场景（单文档；多文件时「该文件」贡献对应退出码并继续）：

- JSON 语法/结构不通过 → `error.code="invalid_json"`，退出码 **1**
- `--duplicate-keys` 发现重复对象键 → `error.code="duplicate_keys"`，退出码 **1**（语法已通过；`result` 仍含根类型等结构字段）
- `--expect-type` 与真实根类型不符 → `error.code="type_mismatch"`，退出码 **1**（语法已通过；若开了 `--duplicate-keys` 则重复键也已通过）。保留真实 `root_kind`、`property_count` / `element_count`、`depth`、`bytes`。`line` / `column` 为 null，**不编造**位置。不写入 `result.get`。人类轨不输出 pretty 正文
- `--get` 指针语法合法但路径不存在 → `error.code="not_found"`，退出码 **1**（语法、可选重复键、可选根类型断言都已通过；不写入 `result.get`）
- `--get` 逐段求值时，当前对象里被引用的解码成员名不唯一 → `error.code="ambiguous_pointer"`，退出码 **1**。保留结构统计与已设置的 `expected_type`，省略 `get`，`line` / `column` 为 null。不输出候选值
- `--get` 指针非法（RFC 6901 语法） → `error.code="invalid_pointer"`，退出码 **3**（仅当语法、可选重复键、可选根类型断言都已通过）
- 非法 UTF-8 字节 → `error.code="invalid_encoding"`，退出码 **3**
- 路径存在但是目录或其他非普通文件（FIFO、socket、字符/块设备，以及指向这些目标的符号链接）→ `error.code="not_a_file"`，退出码 **3**。类型在可能阻塞的打开之前判定。指向普通文件的符号链接仍按普通文件读取
- 空路径字符串，或仅空白的路径 → `error.code="invalid_path"`，退出码 **3**
- 当前平台的非法路径 → `error.code="invalid_path"`，退出码 **3**。Windows 含 `Path.GetInvalidPathChars()` 中的字符（如 `|`）、保留设备名（`NUL` / `CON` / `PRN` / `AUX` / `COM1`–`COM9` / `LPT1`–`LPT9`，大小写不敏感，含 `nul.json` 这类扩展名），以及冒号别名（`NUL:`、`CoN:`、`COM1:`、`NUL:.`）和设备命名空间（`\\.\NUL`）。单个字母加冒号是盘符（`C:`、`C:\file.json`、`C:file.json`），不是非法路径。系统以路径语法错误拒绝的超长路径同样是 **3**。Unix 上 `|`、`NUL`、`NUL:` 可以是普通文件，不因名字本身失败；路径中的 NUL 字节仍是非法路径
- 文件不存在 → `error.code="not_found"`，退出码 **4**
- 无权读取，或文件被占用而无法读取 → `error.code="permission_denied"`，退出码 **5**。其它读取 `IOException`（如共享冲突）保持 5，不改判为 3
- 未知 flag、`--pretty` 与多文件同现、`--pretty` 与 `--get` 同现、`json` 模式下 `--get` 与多文件同现、`--get` 缺 pointer、`--expect-type` 缺值 / 非法值 / 重复指定、`--sort-keys` 缺 `--pretty`（及经由 `--pretty` 的多文件 / `--get` 互斥）、`--input-format` 缺值 / 非法值 / 重复指定、`jsonl` 与 `--pretty` 或 `--sort-keys` 同现、`-` 与其它路径混用 → 退出码 **2**（解析期 / 进入动作前，**不读文件、不读 stdin**；人类轨写 stderr；`--json` 未成功进入命令动作时不保证 envelope）

每份文档的检查顺序固定，前者失败则后者不执行：

1. 严格 UTF-8 解码与 RFC 8259 语法检查
2. 既有 `--duplicate-keys` 重复键检查
3. `--expect-type` 对**原文档根**做类型断言（不是对 `--get` 取出的节点）
4. `--get` 的 pointer 语法
5. `--get` 逐段求值（路径不存在，或引用非唯一成员）

因此 `jsoncheck --expect-type array --get not-a-pointer bad.json` 若 `bad.json` 语法非法，退出 **1** / `invalid_json`，而不是类型或指针错误。语法通过但重复键失败时，退出 **1** / `duplicate_keys`，不做类型断言、不 get。语法与重复键都通过但根类型不符时，退出 **1** / `type_mismatch`，**不解析、不求值指针**（即使指针本身非法，即使路径会碰到重复成员）。只有类型也匹配（或未传 `--expect-type`）之后，才进入指针语法（**3** / `invalid_pointer`）、路径不存在（**1** / `not_found`）或成员不唯一（**1** / `ambiguous_pointer`）。

#### 多文件

当位置参数 **≥2** 个路径时：

1. 按参数顺序逐份读取并校验；**不 fail-fast**（用法错误除外）
2. 人类轨：**每文件一行摘要**（不是单文档那种多行块）。字段仍来自同一 `CheckResult`（I/O 失败无 `CheckResult`，见下）
3. `--json`：**JSONL**，每文件一个完整 envelope（同一 `JsonOut.Envelope` / `FailEnvelope` 序列化，compact，一行一个对象）。禁止包成数组、禁止第二套 schema、禁止末尾汇总 envelope
4. 最终进程退出码 = 各文件退出码的**最大值**
5. 某文件不存在 → 该条退出码 **4**，继续其余。目录/非法 UTF-8 等同理（该条 3，继续）
6. `--pretty` 与多文件同现 → **2**，不读任何文件
7. `--get` 与多文件同现 → **2**，不读任何文件
8. `--duplicate-keys` 合法：对每份分别扫描
9. `--expect-type` 合法：对每份原文档根分别断言；某一份类型不符仍继续其余文件。最终退出码仍取最大值。用法错误（缺值、非法值、重复指定）仍 fail-fast，不读任何文件

成功行：

```
valid  a.json  object  properties=2  depth=2  bytes=24
```

根为 array 时写 `elements=N` 而非 `properties`；标量不写 properties/elements。

校验失败行（有行列时，语法失败与重复键失败）：

```
invalid  bad.json  line=1  column=9  <message>
```

没有行列的失败（本版的根类型不符）不打印空的 `line=` / `column=`，只保留消息：

```
invalid  obj.json  expected root type 'array', found 'object'
```

I/O 失败行（未形成检查结果；stdout 是结果轨，不再另写 stderr，以便脚本按行对齐参数）：

```
error  missing.json  not_found
```

`-q`：每文件一行 `valid` / `invalid` / `error`，不含路径，顺序与参数一致。

颜色只涂状态词（`valid` / `invalid` / `error`）；无色时信息不丢失。

多文件摘要每文件一行。`message` 和重复键块里的 `key`、`pointer` 将回车、换行和制表分别显示为 `\r`、`\n`、`\t`。`--json` 保留原始字符。

#### `--pretty` — 只读美化打印

**仅单文档**（恰好 0 或 1 个路径参数，含省略参数 / 单独 `-` 的 stdin）。与 ≥2 个路径同现 → 退出 **2**。与 `--get` 同现 → 退出 **2**。

语法通过后，把文档经 `Utf8JsonWriter`（`Indented=true`）重序列化到 stdout：

- 2 空格缩进；换行一律 **LF**（不保留输入的 CRLF）
- 根值结束后追加一个换行，便于 POSIX 管道
- 不转义 BMP 非 ASCII（中文键值保持原文）；默认不排序键（按原文顺序），开 `--sort-keys` 才排序
- 这是**重序列化**，不是原字节排版：空白、数字字面量可能被规范化；对象属性按 `JsonDocument` 枚举写出，**重复键会保留在美化输出里**（不当失败，除非同时开了 `--duplicate-keys`）
- **不写回文件**。本版没有 `--in-place` / 输出路径

人类轨（未同时 `-q`）：stdout **只有**美化 JSON，不再打印 `valid` 摘要块。`-q` 优先，仍只打印 `valid` / `invalid`。

`--json`：stdout 仍是 envelope；美化文本放在 `result.pretty`（JSON 字符串，含末尾 `\n`）。未开 `--pretty` 时省略该字段。

语法失败：行为与默认校验失败相同，不产出 `pretty`。

#### `--sort-keys` — 按键名排序的美化打印

只修饰 `--pretty`：缺 `--pretty` → **2**（消息 `--sort-keys requires --pretty`）；与 ≥2 个路径或 `--get` 同现时沿用 `--pretty` 的互斥 → **2**。三者都在读取任何文件 / stdin 之前拒绝；`--json` 时 stdout 为 `usage` FailEnvelope。

排序规则：

- 对每个对象，按 `JsonDocument` 枚举得到的**解码后键名**（`\u0062` 与 `b` 视为同名）用 `StringComparer.Ordinal` 比较，即 UTF-16 码元序（`"10"` < `"9"` < `"A"` < `"_"` < `"a"`；补充平面字符按代理对排在 U+D800 段）。不按区域性、不做大小写折叠、不做 Unicode 规范化
- **稳定**排序：同名键（含转义形式不同但解码后相同者）按原文先后写出，**全部保留**，不去重、不取最后一个
- 递归：对象值、数组内的对象同样排序；**数组元素顺序不变**
- 标量与空容器的输出与普通 `--pretty` 逐字节相同；键与字符串的转义规则也相同
- 2 空格缩进、LF、末尾换行与普通 `--pretty` 相同；对已排序输出再跑一遍得到同一文本（幂等）
- 不是规范化签名：数字、字符串转义不做 JCS / RFC 8785 规范化，不保证跨实现字节一致

输出与优先级：人类轨打印排序后的美化 JSON；`--json` 的 `result.pretty` 即同一字符串，不新增字段。`-q` 优先（只打 `valid` / `invalid`）；`--json` 优先于 `-q`。错误优先级不变：语法失败不产出 pretty；重复键失败与根类型不符时人类轨为 `invalid` 摘要，`--json` 的 `result.pretty` 保留**排序后**文本。

#### `--duplicate-keys` — 重复对象键

对**原始字节**用 `Utf8JsonReader` 扫描（以便给出每次多余出现的行列；不能只读结构摘要）。每个对象作用域内，同一键第二次及以后每次出现记一条：

| 字段 | 说明 |
|------|------|
| `pointer` | RFC 6901 JSON Pointer（`~` → `~0`，`/` → `~1`）；根对象键 `a` 为 `/a`，数组元素为 `/0/a` |
| `key` | 解码后的键名 |
| `line` / `column` | 该次多余出现的键 token（开引号）位置；1-based，列是 UTF-8 字节列 |
| `occurrence` | 该对象内该键的出现序号（2 起） |

`{"a":1,"a":2,"a":3}` → 两条（occurrence 2 与 3）。不同 pointer 下的同名键互不影响。

未发现重复：该文件退出 **0**；`--json` 含 `"duplicates": []`（空数组表示已检查且通过；未开 flag 则省略该字段）。

发现重复：该文件退出 **1**；`valid=false`；`error.code="duplicate_keys"`；`result.message` 为第一条的 `duplicate object key '<key>'`；`result.line` / `column` 取第一条。人类轨（单文档）：

```
invalid
source     dup.json
line       1
column     8
message    duplicate object key 'a'
duplicates 1
pointer    /a
key        a
line       1
column     8
occurrence 2
```

多条时按扫描顺序重复 `pointer` / `key` / `line` / `column` / `occurrence` 组。`duplicates` 行的数字是命中条数。根类型、深度、字节数仍来自成功的语法解析；`properties` 为唯一键个数。

多文件时人类轨只打一行 `invalid  dup.json  line=…  column=…  duplicate object key '…'`；完整命中列表在 `--json` 的 `result.duplicates`。

语法失败时不扫描重复键（先报告 `invalid_json`）。与 `--get` 同现时：重复键失败则不 get（与语法失败相同，走原校验失败）。与 `--expect-type` 同现时：重复键失败则不做类型断言。未开 `--duplicate-keys` 时重复键仍合法，文档不会因此被整篇拒绝。`--get` 是否失败只取决于**被引用的那一段**是否不唯一，与 `TryGetProperty` 的最后值无关；未被引用的重复键留在文档里，不改变本次求值。

#### `--get <pointer>` — JSON Pointer 只读取出（非唯一成员失败见 §1.1）

**仅单文档**（恰好 0 或 1 个路径参数，含省略参数 / 单独 `-` 的 stdin）。不是 jq、不是 JSONPath、不写回。

求值顺序（该文档）：

1. 先按既有规则做语法校验；失败 → 原 `invalid_json` 路径，**不 get**
2. 若开了 `--duplicate-keys` 且发现重复 → 原 `duplicate_keys` 路径，**不 get**
3. 若开了 `--expect-type` 且根类型不符 → 原 `type_mismatch` 路径，**不 get**（也不检查指针语法）
4. 解析 pointer 语法：非法 → 退出 **3**，`error.code="invalid_pointer"`（人类轨写 stderr；`--json` 为 `FailEnvelope`，`result` 为 `null`）
5. 逐段求值。当前值是对象时，用解码后的 token 做 Ordinal 精确匹配并计数：0 次 → 路径不存在；1 次 → 进入该成员；≥2 次 → 成员不唯一，立即失败，不下钻，不保留第一次或最后一次的值。数组下标、标量不能下钻仍按路径不存在处理。空 pointer 没有 token，返回整份文档，不扫描内部重复键
6. 语法合法但路径不存在 → 退出 **1**，`error.code="not_found"`（写死此码，与文件不存在的码相同、退出码不同：文件缺失是 **4**）
7. 引用了不唯一的对象成员 → 退出 **1**，`error.code="ambiguous_pointer"`
8. 命中唯一节点 → 退出 **0**；人类轨打印该节点的紧凑 JSON；`--json` 写入 `result.get`

指针语法（RFC 6901 ABNF）：

- 空字符串 `""` 指向**整份文档**
- 非空必须以 `/` 开头；不以 `/` 开头 → 非法语法（**3**）
- `~0` 解码为 `~`，`~1` 解码为 `/`；`~` 后不是 `0`/`1`（含末尾悬空 `~`）→ 非法语法（**3**）
- 求值时对象成员名 **Ordinal** 精确匹配（JSON 字符串先解码，Pointer 的 `~0`/`~1` 先解码）；数组下标为无前导零的十进制非负整数（`0` 或 `[1-9][0-9]*`）
- 当前对象里该解码名出现多次：求值失败（**1** / `ambiguous_pointer`），不是路径不存在，也不是指针语法错误
- 数组上的 `-`、带前导零的下标、非数字 token、对标量继续下钻、缺失成员、下标越界：均为**路径不存在**（**1** / `not_found`），不是语法错误

人类轨（取出成功）：stdout **只有**该节点的紧凑 JSON（`Utf8JsonWriter` 非缩进重序列化）加末尾 LF。标量也走同一规则：`1`、`true`、`null`、`"hi"`（带 JSON 字符串引号），不另打印原文/裸字符串。不再打印 `valid` 摘要块。`-q` 成功时同样打印该紧凑 JSON。

`--json`：stdout 仍是 envelope；`result.get` 为 JSON 值（object / array / string / number / boolean / null），与人类轨紧凑 JSON **同源**（同一 `JsonElement` 克隆）。未开 `--get` 或未成功取出时省略 `result.get`。结构字段（`root_kind` / `depth` / `bytes` 等）在语法通过后仍给出。

路径不存在时人类轨（单文档，无 `--json`）：

```
invalid
source     config.json
message    JSON Pointer '/a/x' not found
```

不输出 `line` / `column`（不是语法定位）。`-q` 仅 `invalid`。`--json`：`ok=false`，`valid=false`，`error.code="not_found"`，`result.message` 同上，省略 `get`；`root_kind` 等结构字段仍在。

成员不唯一时人类轨（单文档，无 `--json`）同样是失败摘要，message 为 `JSON Pointer '<pointer>' is ambiguous; object member '<name>' is not unique`。`<name>` 是解码后的成员名，不是候选节点。不打印 `line` / `column`，不打印任一候选节点。`-q` 仅 `invalid`。`-v` 因为没有行列，不追加摘录、不打印 `^`。`--json`：`ok=false`，`valid=false`，`error.code="ambiguous_pointer"`，`error.message` 与 `result.message` 同源，省略 `get`，`line` / `column` 为 null；`source`、`root_kind`、`property_count` / `element_count`、`depth`、`bytes` 以及已设置的 `expected_type` 仍在。

例如 `{"a":1,"a":2}` 与 `--get /a` 失败；`{"a":{"b":1},"a":{"b":2}}` 与 `--get /a/b` 在成员 `a` 上失败，不返回 `2`；`{"a":{"b":1,"b":2}}` 与 `--get /a` 成功（`a` 唯一，值内部的重复键不在本段被引用），与 `--get /a/b` 则在成员 `b` 上失败。`{"a":1,"\u0061":2}` 与 `--get /a` 失败，因为解码后都是 `a`。`{"a/b":1,"a/b":2}` 与 `--get /a~1b` 失败；`{"a/b":1,"a~1b":2}` 与 `--get /a~1b` 命中 `1`。`{"ok":1,"a":1,"a":2}` 与 `--get /ok` 命中 `1`。`{"a":1,"a":2}` 与 `--get ''` 成功并返回整份文档。`{"a":null}` 与 `--get /a` 仍返回 JSON null；`{"a":null,"a":1}` 与 `--get /a` 失败。输入文件字节不变。

`--get` 与 `--pretty` 同现 → **2**，不读文件。`--get` 与 ≥2 个路径同现 → **2**。`--expect-type` 不改变这两条互斥。

#### `--expect-type <type>` — 原文档根类型断言

比较的是语法通过后的**根值**类型，不是某个属性，也不是 `--get` 取出的节点。不是 JSON Schema：不检查属性是否存在、元素类型、字符串格式、数值范围或 `additionalProperties`。不改写、不重排、不写回 JSON。

允许的取值只有这六个**小写**单词，Ordinal 精确匹配：

| 取值 | 匹配的 JSON 根 |
|------|----------------|
| `object` | `{...}` |
| `array` | `[...]` |
| `string` | `"..."`，包括内容恰好是 `null` 的字符串 `"null"` |
| `number` | JSON 数字 |
| `boolean` | JSON `true` **与** `false`（两个字面量都是 boolean；flag 不接受 `true` / `false` 作为类型名） |
| `null` | JSON 字面量 `null`。这是参数字符串 `null`，不是“没传 flag” |

未传 flag：不做断言，`result` 省略 `expected_type`。传了 flag：凡形成 `CheckResult` 的结果（含更早的语法失败、重复键失败，以及类型断言本身和其后的 `--get`）都写出 `expected_type`，值为该参数字符串。JSON 里它是字符串，期望 JSON null 时为 `"expected_type":"null"`，不是 JSON null，也不会因为值为 `null` 而被省略。I/O 失败与非法指针语法的 `result` 仍为 `null`，没有该字段。

用法错误（读取前拒绝，不打开路径、不读 stdin）：

- 只写 `--expect-type` 不给值 → **2**
- 值不是上表六个小写单词（`Object`、`NULL`、`true`、`false`、空串、其它词）→ **2**
- 同一命令出现两次及以上 `--expect-type`（值相同也算重复）→ **2**

类型相符：该文件继续后续 `--get`（若有），退出码贡献 **0**（`--get` 另有失败时按其规则）。`result.valid=true` 时 `expected_type` 仍在。

类型不符：

- 退出码 **1**；`ok=false`；`result.valid=false`；`error.code="type_mismatch"`
- `error.message` 与 `result.message` 同源：`expected root type '<expected>', found '<root_kind>'`
- `root_kind` 是真实根类型；object / array 的 `property_count` / `element_count`、`depth`、`bytes` 与断言前的语法统计相同
- `line` / `column` 为 null
- 不执行 `--get`
- 人类轨（单文档、非 `-q`、非 `--json`）：`invalid` 摘要块，有 `source` 与 `message`，**没有** `line` / `column`，也**不**打印 pretty 正文
- `-q`：一词 `invalid`
- `-v`：没有行列，不追加出错行摘录，不打印 `^`
- `--json`：若同时开了 `--pretty`，`result.pretty` **保留**（与重复键失败相同：语法已通过就按 `JsonDocument` 枚举写入）；未开 `--pretty` 则省略。若同时开了 `--duplicate-keys` 且没有重复，`duplicates` 为 `[]`

与 `--pretty` 同现且类型相符：人类轨仍只输出美化 JSON（与未加 `--expect-type` 的 `--pretty` 相同）。与 `--get` 同现且类型相符：人类轨仍只输出取出节点的紧凑 JSON。

多文件：每份独立断言并继续。类型不符的人类轨是一行，且不含空的 `line=` / `column=`。`--json` 仍是 JSONL，该行 envelope 带 `type_mismatch`。

#### `--assert <[type:]pointer>` — 按节点断言

`jsoncheck --assert /name --assert string:/name config.json` 先检查成员存在，再检查它是字符串。参数以 `/` 开头或为空时，整段是 RFC 6901 指针，存在即通过，值为 null 也通过。其余参数按第一个冒号拆分为六种小写类型之一和指针。例如 `object:` 检查根类型，`""` 检查根存在，`/` 引用空键，`null:/a~1b/~0/0` 检查键 `a/b` 下键 `~` 对应数组首项为 null。键中的冒号和等号按原文处理。数组索引与对象重名规则同 `--get`。

读输入前检查选项组合与各条语法。缺值、类型名非法或互斥选项混用为 **2**（`usage`），指针非法为 **3**（`invalid_pointer`）。求值前沿用语法、显式 `--duplicate-keys`、`--expect-type` 的检查顺序，前置失败省略 `assertions`。通过后对同一文档按参数顺序求值，重复项保留，一项失败也会检查其余项。全通过为 **0**，有失败为 **1**（`assertion_failed`），保留结构字段，不编造错误行列。多文件及 JSONL 继续处理，退出码取最大值。

人类轨按序显示编号、JSON 字符串形式的指针、预期类型（存在检查用 `exists`）、实际类型（无唯一节点用 `-`）及通过状态或失败码。单文档每项一行，多文件或 JSONL 在各自摘要行追加各项。人类轨 `-q` 只保留原有状态词。两轨都不附带节点值。

### 2.3 stdin 与 JSON Lines

`json` 模式（默认）**不做**逐行批处理。单独 `-` / 省略参数表示把 stdin **整份**当作一个 JSON 值。`-` 与其它路径混用 → **2**。stdin 内容里的多文档、未加 `--input-format jsonl` 的 JSONL 仍是语法失败（一份文档只允许一个顶层值）。`--get`、`--expect-type` 与 `--pretty --sort-keys` 可用于这种 stdin。`--expect-type`、`--sort-keys` 与 `--input-format` 的用法错误在读取 stdin 之前拒绝（stdin 保持打开也立即退出 **2**）。

`jsonl` 模式把 stdin 当作记录流：原始字节、按 LF 分帧、逐条输出。使用 `--quality` 时按行累计，输入结束后输出一份报告。不使用会把非法字节替换掉的控制台解码。stdout 被对端关闭时有界退出 **1**，不继续写。

### 2.4 示例即契约

当前 `--help` 展示十五条示例，含 `jsoncheck --assert /name --assert string:/name config.json`（`name` 为字符串时退出 0）；历史 §2.2 十一条功能示例保留回归，每条都有对应命令级测试（临时目录写入 `config.json` / `dup.json` / `a.json` / `b.json` / `good.json` / `bad.json` / `events.jsonl`，或 stdin）。其中 `jsoncheck a.json b.json` 两份合法 → 退出 **0**；`jsoncheck good.json bad.json` 一份非法 → 最终退出 **1**；`jsoncheck --get /a/b` 配 stdin `{"a":{"b":1}}` → 退出 **0**，stdout 为 `1\n`；`jsoncheck --expect-type object config.json` 在根为 object 时 → 退出 **0**；`jsoncheck --pretty --sort-keys config.json` → 退出 **0**，stdout 为按键名排序的美化 JSON。`jsoncheck --input-format jsonl events.jsonl` 在两条合法记录时 → 退出 **0**，人类轨两行且带 `record_line`。`jsoncheck --input-format jsonl --get /ok -` 配 stdin `{"ok":1}\n{"ok":2}\n` → 退出 **0**，stdout 为 `1\n2\n`。

## 3. 退出码表

| 退出码 | 含义 | 触发场景 |
|--------|------|----------|
| 0 | 成功 | 文档是合法 JSON；若开了 `--duplicate-keys` 则同时无重复键；若开了 `--expect-type` 则根类型相符；若开了 `--get` 则指针命中；若开了 `--assert` 则全部通过。多文件或 `jsonl` 时表示**全部**已处理的文件和记录成功。`jsonl` 的空输入默认成功，仍须满足显式最低记录数 |
| 1 | 一般性失败 / 结果为否 | 整批记录数不足；有节点断言失败；或语法或基本结构校验不通过（含超深度、尾随内容、空输入、`jsonl` 空行）；或 `--duplicate-keys` 发现重复键；或 `--expect-type` 根类型不符；或 `--get` 路径不存在；或 `--get` 引用了不唯一的对象成员。多文件或 `jsonl` 时若最大值为此码。标准流写失败也是此码（`io_error`），并立即停止 |
| 2 | 用法错误 | 规则选项缺值、重复、混用或使用 stdin，质量报告的格式、互斥、样本上限或重复指针错误，`--assert` 缺值、类型非法或与取值、美化、排序同用，未知 flag、`--pretty` 与多文件同现、`--pretty` 与 `--get` 同现、`json` 模式下 `--get` 与多文件同现、`--get` 缺 pointer、`--expect-type` 缺值 / 非法值 / 重复指定、`--sort-keys` 缺 `--pretty`、`--input-format` 缺值 / 非法值 / 重复指定、`jsonl` 与 `--pretty` 或 `--sort-keys` 同现、`-` 与其它路径混用；工件选项缺值、非法值、重复或混用；响应文件读取失败或循环引用 |
| 3 | 输入无效 | 质量规则无效或越界、连续数组长度超限、`--assert` 指针非法、非法 UTF-8、空路径、当前平台的非法路径、路径不是普通文件、`--get` 指针非法语法（`json` 模式仅当该文档已通过语法、重复键与根类型断言；`jsonl` 模式在读取前拒绝） |
| 4 | 资源不存在 | 文件不存在 |
| 5 | 权限不足 | 无权读取该文件；文件被占用而无法读取；读取中途的 `IOException`。不是非法路径的兜底码 |
| 10-63 | 暂无占用 | 预留 |
| 124 | 超时 | 预留（本版无长耗时操作，不会出现） |

多文件与 `jsonl`：各文件、各记录独立贡献上表中的 0/1/3/4/5，进程退出码取**最大值**。用法错误（2）fail-fast，不读文件。`json` 模式的 `--get` 仅单文档，不进入多文件循环。`jsonl` 的 `--get` 进入记录循环，但非法语法在读取前退出 **3**。`--expect-type` 进入多文件和 `jsonl` 循环，逐份或逐条断言。

v0.8 实际可能出现的退出码：0、1、2、3、4、5。没有为 `ambiguous_pointer` 或 `io_error` 占用 10–63。`io_error` 只表示 stdout 写失败，退出 **1**。

## 4. JSON 输出

以下示例为普通校验输出。`--quality`、`--baseline` 和 `diff` 的输出与错误规则见文首及[输出 Schema](../schemas/jsoncheck-output.schema.json)。

### 4.1 Envelope

成功（未开 `--pretty` / `--duplicate-keys` / `--get` / `--expect-type` 时不含这四项字段）：

```json
{
  "tool": "jsoncheck",
  "version": "0.14.0",
  "command": "jsoncheck",
  "ok": true,
  "result": {
    "source": "config.json",
    "valid": true,
    "root_kind": "object",
    "property_count": 18,
    "element_count": null,
    "depth": 2,
    "bytes": 1234,
    "line": null,
    "column": null,
    "message": null
  },
  "error": null
}
```

`--pretty` 成功时 `result` 增加 `"pretty": "{\n  ...\n}\n"`。`--duplicate-keys` 且无重复时增加 `"duplicates": []`。`--get` 成功时增加 `"get": <JSON 值>`（例如 `"get": 1` 或 `"get": {"b":1}`），不是 JSON 字符串。`--expect-type` 形成 `CheckResult` 时增加 `"expected_type": "object"` 这类字符串；未传 flag 时该键不出现。

语法失败（`ok=false` 且 `result` 仍给出定位，供机器消费；`error` 为 conventions §3.2 的 `{code,message}`）：

```json
{
  "tool": "jsoncheck",
  "version": "0.14.0",
  "command": "jsoncheck",
  "ok": false,
  "result": {
    "source": "config.json",
    "valid": false,
    "root_kind": null,
    "property_count": null,
    "element_count": null,
    "depth": null,
    "bytes": 40,
    "line": 14,
    "column": 9,
    "message": "..."
  },
  "error": {
    "code": "invalid_json",
    "message": "..."
  }
}
```

重复键失败（语法已通过，结构字段仍在；`duplicates` 非空）：

```json
{
  "tool": "jsoncheck",
  "version": "0.14.0",
  "command": "jsoncheck",
  "ok": false,
  "result": {
    "source": "dup.json",
    "valid": false,
    "root_kind": "object",
    "property_count": 1,
    "element_count": null,
    "depth": 2,
    "bytes": 13,
    "line": 1,
    "column": 8,
    "message": "duplicate object key 'a'",
    "duplicates": [
      {
        "pointer": "/a",
        "key": "a",
        "line": 1,
        "column": 8,
        "occurrence": 2
      }
    ]
  },
  "error": {
    "code": "duplicate_keys",
    "message": "duplicate object key 'a'"
  }
}
```

`--get` 路径不存在（语法已通过，结构字段仍在；省略 `get`）：

```json
{
  "tool": "jsoncheck",
  "version": "0.14.0",
  "command": "jsoncheck",
  "ok": false,
  "result": {
    "source": "-",
    "valid": false,
    "root_kind": "object",
    "property_count": 1,
    "element_count": null,
    "depth": 3,
    "bytes": 13,
    "line": null,
    "column": null,
    "message": "JSON Pointer '/a/x' not found"
  },
  "error": {
    "code": "not_found",
    "message": "JSON Pointer '/a/x' not found"
  }
}
```

`--get` 引用非唯一成员（语法已通过；省略 `get`；`line` / `column` 为 null；未传 `--expect-type` 时没有 `expected_type`）：

```json
{
  "tool": "jsoncheck",
  "version": "0.14.0",
  "command": "jsoncheck",
  "ok": false,
  "result": {
    "source": "-",
    "valid": false,
    "root_kind": "object",
    "property_count": 1,
    "element_count": null,
    "depth": 2,
    "bytes": 13,
    "line": null,
    "column": null,
    "message": "JSON Pointer '/a' is ambiguous; object member 'a' is not unique"
  },
  "error": {
    "code": "ambiguous_pointer",
    "message": "JSON Pointer '/a' is ambiguous; object member 'a' is not unique"
  }
}
```

根类型不符（语法已通过；`line` / `column` 为 null；`expected_type` 为字符串 `"array"`，不是 JSON null）：

```json
{
  "tool": "jsoncheck",
  "version": "0.14.0",
  "command": "jsoncheck",
  "ok": false,
  "result": {
    "source": "config.json",
    "valid": false,
    "root_kind": "object",
    "property_count": 1,
    "element_count": null,
    "depth": 2,
    "bytes": 7,
    "line": null,
    "column": null,
    "message": "expected root type 'array', found 'object'",
    "expected_type": "array"
  },
  "error": {
    "code": "type_mismatch",
    "message": "expected root type 'array', found 'object'"
  }
}
```

同时 `--pretty` 时，上例再带 `pretty`（语法已通过就保留，规则与重复键失败相同）。人类轨仍是 `invalid` 摘要，不打印这段 pretty 正文。

I/O 类失败与非法 pointer 语法（未形成检查结果，或指针语法失败不附着校验结果）：`ok=false`，`result` 为 `null`，`error` 非空。普通校验时 `command` 恒为 `"jsoncheck"`。

### 4.2 result schema

| 字段 | 可空性 | 说明 |
|------|--------|------|
| `source` | 否 | 文件路径或 `"-"` |
| `valid` | 否 | 是否通过本轮校验（语法 + 可选重复键 + 可选根类型 + 可选 `--get` 命中唯一节点或 `--assert` 全部通过） |
| `root_kind` | 语法失败时 `null` | `object` / `array` / `string` / `number` / `boolean` / `null`；重复键失败、Pointer 不存在或成员不唯一时仍给出 |
| `property_count` | 根非 object 或语法失败时 `null` | 根对象直接属性的唯一键个数 |
| `element_count` | 根非 array 或语法失败时 `null` | 根数组直接元素个数 |
| `depth` | 语法失败时 `null` | 最大嵌套深度（§2.2） |
| `bytes` | 否 | 去 BOM 后的 UTF-8 字节数（语法失败时仍给出已读长度） |
| `line` | 仅语法和重复键失败时给出，其余为 `null` | 1-based 行号 |
| `column` | 仅语法和重复键失败时给出，其余为 `null` | 1-based 行内 UTF-8 字节列 |
| `message` | 成功时 `null` | 解析器诊断原文、重复键、根类型或取值错误信息，或节点断言失败数量 |
| `pretty` | 未开 `--pretty` 时省略 | 美化 JSON 文本（含末尾换行）；开 `--sort-keys` 时为排序后文本，与人类轨同源，不另设字段 |
| `duplicates` | 未开 `--duplicate-keys` 时省略 | 重复键命中数组；已检查且通过则为 `[]` |
| `get` | 未开 `--get` 或未成功取出时省略 | 命中节点的 JSON 值（同源 `JsonElement`） |
| `assertions` | 仅执行了节点断言时出现 | 非空数组，每个参数对应一项，见下文 |
| `expected_type` | 未传 `--expect-type` 时省略 | 所要求的根类型字符串。文档或记录完成解码后保留，包括语法失败与重复键失败。记录级编码失败省略。期望 JSON null 时值为字符串 `null`，序列化为 `"expected_type":"null"`，不因与 JSON null 同字而省略 |
| `record_line` | `json` 模式省略；`jsonl` 形成记录结果时必有 | 该路径实例内从 1 开始的物理行号，64 位，JSON 数字。文件级失败的 `result` 为 null，没有此字段。默认 `json` 模式的 envelope 不得出现此键 |

人类轨与 `--json` 轨共用 `CheckResult`（conventions §3.1）。

`duplicates[]` 元素：`pointer`、`key`、`line`、`column`、`occurrence`（见 §2.2）。

每个 `assertions[]` 项固定包含五个字段，`pointer` 为原始指针，`expected_type` 为类型名或 JSON null（只检查存在），`actual_type` 为实际类型名或 JSON null（缺失或歧义）。类型名 `"null"` 表示已命中 JSON null。`passed` 为布尔值，`error_code` 成功为 JSON null，失败为 `not_found`、`ambiguous_pointer` 或 `type_mismatch`。例如：

```json
{"pointer":"/x","expected_type":"string","actual_type":"null","passed":false,"error_code":"type_mismatch"}
```

[输出 Schema](../schemas/jsoncheck-output.schema.json) 采用 Draft 2020-12，自含定义，逐个验证完整 envelope。只描述工具输出，不校验输入文档的 Schema。

### 4.3 错误码（error.code）

`invalid_rules` · `quality_failed` · `assertion_failed` · `invalid_json` · `duplicate_keys` · `type_mismatch` · `ambiguous_pointer` · `invalid_encoding` · `input_too_large` · `invalid_path` · `invalid_pointer` · `not_a_file` · `not_found` · `permission_denied` · `usage` · `io_error`

`io_error` 只用于 stdout 写失败（退出 **1**）。此时不再向 stdout 写 envelope；进程退出码就是信号。`jsonl` 记录级 `invalid_encoding` 的 `result` 不是 null。

`not_found` 同时用于文件不存在（退出 **4**，`result=null`）与 `--get` 路径不存在（退出 **1**，`result` 含结构字段）。以退出码区分。`ambiguous_pointer` 只用于 `--get` 引用了当前对象中不唯一的成员（退出 **1**，`result` 含结构字段且省略 `get`）。它不是全篇重复键检查：那仍是显式 `--duplicate-keys` 的 `duplicate_keys`。

### 4.4 多文件 JSONL

≥2 个路径且 `--json`、并且输入格式是 `json`：stdout 为 JSONL，每文件一行完整 compact envelope，字段与 §4.1 相同（`version` 为 `0.14.0`），**不含** `record_line`。传了 `--expect-type` 时，每个已形成 `CheckResult` 的文档都带 `expected_type`；I/O 失败行的 `result` 仍为 `null`。

普通校验同时指定 `--input-format jsonl` 和 `--json` 时，每条记录一行，`version` 为 `0.14.0`，记录结果含 `record_line`。空输入没有行。文件级失败另起一行且 `result` 为 null。

- 校验完成：该行即 `JsonOut.Envelope(CheckResult)`（`ok` 跟随该文件 `valid`）
- I/O 失败：该行即 `JsonOut.FailEnvelope`（`result=null`，`error.code` 为该文件的码）
- 禁止 `[ envelope, envelope ]` 数组包装，禁止裸 `result`，禁止全部文件结束后再写一行汇总
- `json` 模式单文件 / stdin 的 `--json` **不是** 多行流（仍是一个 envelope，与 v0.6.1 相同，仅 `version` 变化，且没有 `record_line`）
- `json` 模式的 `--get` 不进入多文件 JSONL。`jsonl` 模式的 `--get` 进入记录流
- `--expect-type` 进入多文件 JSONL 和 `jsonl` 记录流，逐份或逐条断言

## 5. 平台与编码规则

- 路径参数在 Windows 上同时接受 `/` 与 `\`；Linux/macOS 按 POSIX 路径
- 所有文本输入按 UTF-8 处理（conventions §4）；UTF-8 BOM 可接受
- JSON 空白允许 LF / CR / CRLF；字符串内未转义控制字符仍非法
- 诊断行号跟随 System.Text.Json：LF 与 CRLF 另起一行；单独的 CR 只算空白，不另起一行
- 错误列是该行内 1-based UTF-8 字节列，含多字节字符的行不要按终端显示列理解。`-v` 的 `^` 使用同一字节列
- `--pretty`（含 `--sort-keys`）与 `--get` 的重序列化输出一律 LF，不保留输入换行风格（换行风格本身不是校验目标，那是 encx 的领域）
- `--get` 的紧凑 JSON 不转义 BMP 非 ASCII（中文键值保持原文）

## 6. 非目标

- ❌ 不做 jq / JSONPath / JMESPath 任意查询（本版 `--get` 只做 RFC 6901 JSON Pointer 取值）
- ❌ 不做 JSON Schema / OpenAPI 校验生态。`--expect-type` 只比较根类型六选一，不校验内部形状
- ❌ `--get` 不与 `--assert` 混用。`--expect-type` 只检查原文档根，内部节点类型用 `--assert` 检查
- ❌ 不做原地改写、`--set`、`--diff`、原子写回（那会变成编辑器；写回必须将来带 `--dry-run`）
- ❌ `--sort-keys` 只读、仅配合 `--pretty`、仅单文档；不是规范化签名 / JCS（RFC 8785），不写回，不重排数组，不去重；`--pretty` 只进 stdout
- ❌ 不做 JSONC / 注释 / 尾随逗号作为输入兼容。JSONL **输入**只在显式 `--input-format jsonl` 时启用；默认 `json` 仍把多顶层值视为语法失败。普通检查的多文件 `--json` 仍是 envelope 流
- ❌ 不做 YAML / TOML / XML
- ❌ 不做默认（无 flag）的重复键失败；未开 `--duplicate-keys` 时重复键合法且不报告
- ❌ 不做 stdin 路径列表。`json` 模式的单独 `-` 仍是整份一份文档
- ❌ 不承诺无限大输入。普通校验分块处理，根键去重仍需要内存。需 DOM 的模式整份读入文档或单条记录
- ❌ `json` 模式的 `--get` 不做多文档、不与 `--pretty` 组合、不写回。`jsonl` 的 `--get` 可以多记录、多文件，仍不与 `--pretty` 组合，仍不写回
- ❌ `--expect-type` 不修改 JSON，不放宽 `--pretty` / `--get` 的互斥；`jsonl` 另禁止 `--pretty` / `--sort-keys`
- ❌ 不按文件扩展名或内容猜测输入格式；不引入 JSON Schema 依赖

多文件汇总已在 v0.3 交付；`--get` 已在 v0.4 交付，不再列为非目标。

## 7. 依赖评估

按 [conventions.md §10](../conventions.md) 依赖选型评估框架：

| 库 | 用途 | 版本 | 替选 | 选型理由 | AOT 兼容性 |
|----|------|------|------|----------|-----------|
| System.CommandLine | CLI 解析 | 2.0.10 | ConsoleAppFramework | 与 pathx/whichx/timex 同一官方库；Microsoft Learn 确认 trim-friendly / AOT-capable | ✅ |
| System.Text.Json | JSON 语法解析、美化（`Utf8JsonWriter`）、节点表示（`JsonElement`）与 envelope 源生成序列化 | 运行时自带（.NET 10） | Newtonsoft.Json | 官方解析器负责 RFC 8259；`JsonSerializerContext` 源生成；`JsonDocument`/`JsonException` 提供行列；重复键扫描用 `Utf8JsonReader`。`--get` 的 RFC 6901 适配在 `JsonPointer`，枚举对象成员并在同名不唯一时失败，不用 `TryGetProperty` 的最后值 | ✅ |

当前无第三方 JSON 库，因为官方实现已承担 JSON 语法解析；这不是后续不得引入成熟依赖的限制。新增标准能力时按 conventions §10 重新评估覆盖、许可、维护、AOT 与体积。测试依赖（xunit 等）不入发布物。不改 kvx。

## 8. AOT 发布配置（C# 线）

csproj 采用 [conventions.md §9.2](../conventions.md) 标准模板（`PublishAot` + `InvariantGlobalization` + `StripSymbols`）。`InvariantGlobalization` 已在 `Directory.Build.props` 全局启用。AOT 不支持交叉编译，各 RID 在对应平台编译（CI 矩阵见 conventions §11）。

| RID | 产物命名 |
|-----|----------|
| `win-x64` | `jsoncheck.exe` |
| `linux-x64` | `jsoncheck` |

体积与冷启动预算见 conventions §9.3。`JsonOut.ToolVersion` 与 csproj `<Version>` 必须同为 `0.14.0`。

## 9. 实现与测试要点

- 项目位置：`xutils-dotnet/src/Jsoncheck/` + `xutils-dotnet/tests/Jsoncheck.Tests/`，挂入 `XUtils.slnx`（本版不改 slnx）
- 分层对齐 conventions §14：`Program.cs` 纯入口 + `Cli/` + `Cli/Commands/RootCommand.cs` + `Core/` + `Output/` + `Docs/`；目录不映射命名空间
- `JsonChecker.Check(ReadOnlyMemory<byte>, source, pretty, duplicateKeys, jsonPointer, expectedType, sortKeys)` 纯函数，零 I/O。根类型用同一次 `JsonDocument` 的根 `ValueKind` 比较，不第二次解析。文件/stdin 读取在 `CommandRuntime`；Pointer 解析/求值在 `JsonPointer`。`--expect-type` 的缺值、非法值、重复指定在读取前拒绝
- 命令级 golden：人类轨与 `--json` 轨双覆盖；当前帮助十五例及历史十一条功能示例均有对应测试（§2.4），含两份合法退出 0、一份非法最终 1、`--get /a/b` 配 `{"a":{"b":1}}` 退出 0 且 stdout 为 `1\n`、`--expect-type object config.json` 退出 0、`--pretty --sort-keys config.json` 退出 0 且输出排序，以及两条 `jsonl` 示例。默认 `json` 模式的 envelope 当前 `version` 为 `0.14.0`，没有 `record_line`
- 必测跨平台用例：CRLF 文档仍合法；UTF-8 中文键值合法；错误列按字节；Windows 路径 `/` 与 `\`；`--pretty` 输出 LF；无 `--duplicate-keys` 时 `{"a":1,"a":2}` 仍 valid
- 多文件必测：两份合法 → 0、一行一个摘要；一份非法 → 1 且两行都写出；缺失文件 → 该条 4 并继续；`--json` 为 JSONL 而非数组；`--pretty` 与两路径 → 2；`-` 与路径混用 → 2
- `--get` 必测：命中标量/对象/数组；空 pointer 整份文档；`~0`/`~1` 转义；非法语法 → 3；路径不存在 → 1 / `not_found`；语法失败不 get；与 `--pretty` → 2；与两路径 → 2；stdin 与单文件均可；`--json` 的 `result.get` 为 JSON 值而非字符串
- `--get` 非唯一成员必测：根与嵌套重复、路径中间节点歧义、JSON `\u` 解码后同名、Pointer 转义后的同名、无关重复仍成功、空 pointer 不拒绝内部重复、缺失路径仍是 `not_found`、语法 / `--duplicate-keys` / 根类型 / 指针语法优先于 `ambiguous_pointer`；人类轨与 `--json` 同源，`-q` 为 `invalid`，不输出候选值；输入文件字节不变。替换 v0.6.0 “取最后值并成功”的旧期望，不删掉这组输入来让测试变绿
- `--quality` 覆盖根与转义指针、单行多个问题、坏字节与行号、空输入、前置错误、跨文件继续、脱敏、上限及样本截断。
- `--assert` 必测：根与空键、六种类型、缺失与 null、解码重名、转义、重复与多条件失败、前序错误优先级、多文件与 JSONL、安静模式、机器报告及人类轨转义。
- `--expect-type` 必测：六种根类型命中与失配；`true` 与 `false` 都是 `boolean`；JSON `null` 命中 `null`，字符串 `"null"` 对 `null` 失配、对 `string` 命中；未传 flag 的结果不含 `expected_type`；语法 / 重复键 / 类型 / 指针的优先级；类型失败不 get、不印人类 pretty，但 `--json` 保留 `pretty`；多文件混合失败继续且取最大退出码；无行列摘要不印空 `line=` / `column=`；stdin、BOM、坏 UTF-8；缺值、非法值、重复指定在读取前退出 2；人类 / `-q` / `-v` / `--json`
- `--sort-keys` 必测：嵌套对象递归排序；数组不重排但内部对象排序；Unicode 与转义键按解码名 Ordinal；同名键稳定且全保留；标量与空容器同普通 `--pretty`；幂等；不传时 `--pretty` 保持原文顺序；人类轨与 `result.pretty` 同源；`-q` / `--json` 优先级；语法 → 重复键 → 根类型的优先级（失败时 `--json` 保留排序后 pretty）；缺 `--pretty`、多文件、与 `--get` 同现在读取前退出 2（真实子进程 stdin 保持打开也立即退出）
- 非普通文件：Unix FIFO 与指向 FIFO 的符号链接，人类轨与 `--json` 均为 `not_a_file` / **3**，stdout 无检查结果，且在时限内返回；普通 JSON 文件与普通文件链接仍成功。夹具限时，超时杀掉子进程。Windows 命名管道同样在打开前拒绝。不在本机实跑的 Unix 用例不能算验收通过
- `jsonl` 必测：LF / CRLF / 末尾无 LF；空流、空行、连续空行；对象、数组与全部标量；记录前导 BOM 为 `invalid_json`；非法 UTF-8 为 `invalid_encoding` 且继续下一条；跨读取块的多字节字符与记录边界；深度 64 / 65；坏行之后的好行；多文件与重复路径；64 位行号；重复键 / 根类型 / Pointer 的组合与优先级；默认模式不出现 `record_line`。真实子进程：stdin 未关闭时首条已经输出；非法选项不空等 EOF；消费者关闭 stdout 后有界退出。断管不能只在内存 `StringWriter` 里模拟
- `scripts/smoke/cases/jsoncheck.ps1` 核对当前版本、断言、质量规则和错误脱敏。实物使用独立夹具，另用 `task_acceptance.py` 核对当前帮助示例、读入顺序、文件权限及断管。

### JSONL 分帧与基准

按块查找 LF。CR 仅在紧贴 LF 时移除。末行无 LF 时保留尾部 CR。中断不交付半行，枚举器不拥有输入流。普通校验直接处理借用的片段，跨行复用工作窗口。需要完整记录时按行合并片段，交出的数组不随读缓冲复用而改变，超长记录的临时缓冲在该行结束后释放。下列基准只测完整记录分帧。

分别执行以下命令，比较同一机器、同一固定 SDK 下新旧实现的五轮数据。旧版将同一份 `JsonlFramerBenchmark.cs` 放到其测试目录即可。短行 500000 条，每条 63 字节。长行 512 条，每条 65537 字节，均另加 CRLF。先核对行号和内容，再计分帧吞吐（含终止符）、当前线程分配和测试宿主峰值工作集。峰值含输入和运行时开销，基准不代表端到端 JSON 解析速度。

```sh
dotnet test xutils-dotnet/tests/Jsoncheck.Tests -c Release --filter FullyQualifiedName~JsonlFramerBenchmark.ShortLines --logger "console;verbosity=detailed"
dotnet test xutils-dotnet/tests/Jsoncheck.Tests -c Release --filter FullyQualifiedName~JsonlFramerBenchmark.LongLines --logger "console;verbosity=detailed"
```

### 指定 AOT 产物的黑盒验收

在仓库根运行 `python xutils-dotnet/tests/Jsoncheck.Tests/aot_acceptance.py <AOT 可执行文件绝对路径> --fixtures <本任务新建夹具目录> --report <报告绝对路径>`。Linux 可用 `python3`；报告父目录须已存在，夹具目录须未存在。验收器直接启动所指定产物，覆盖十一条帮助示例、双轨输出、编码与 JSONL 边界、Pointer 和类型优先级、排序、权限及流式进程场景，并保全原始输入输出、退出码和产物 SHA256。失败或超时使验收失败，不替代全 solution Release 测试和原 smoke。smoke 通过 `-BinariesRoot` 指向本次 AOT 产物并单独记录实际路径及哈希。

## 10. 历史 v0.7.1 范围

v0.7.1 仅修复重定向 stdout 对控制台代码页的错误依赖：原始写入固定为无 BOM 的 UTF-8，保留 JSON 值与 Unicode 路径；Windows CP936 下输入 `{"a":"العربية"}` 配 `--get /a -` 不再输出 `"???????"`，JSON envelope、JSONL 及 pretty 同源输出也覆盖。交互终端、help 和 stderr 仍遵循原终端编码，不修改系统或共享控制台代码页。无新 flag、无输入/退出码/字段变化，保留已有换行和断管有界退出；不移动 `jsoncheck-v0.7.0`。默认 JSON 与显式 JSONL 的完整契约继续适用，版本为 `0.7.1`。回归用真实子进程及独立隐藏控制台 CP936，严格检查原始 UTF-8 字节和取值，不以替换字符或解码回退掩盖损坏。

### v0.7.0 范围（已发布）

v0.7 交付 JSON Lines 输入的完整校验流程：`--input-format json|jsonl`（默认 `json`）、文件与 stdin、逐记录校验和 `--get`、错误定位、坏记录继续、双轨输出、增量读取与逐条 flush。默认 `json` 模式除版本号外与 v0.6.1 一致，envelope 不新增 `record_line`。不引入 JSON Schema、JSONC、jq 或写回。完成此功能包后 jsoncheck 进入维护。不覆盖 `jsoncheck-v0.6.1`。

### v0.6.1 范围（已发布）

v0.6.1 只纠正 JSON Pointer 对非唯一对象成员的求值：引用当前对象中重复的解码成员名时退出 **1** / `ambiguous_pointer`，不再返回最后值。依赖该最后值的脚本会失败，这是明确的兼容性影响。不新增 flag，不把重复键变成默认语法错误，不替换 `System.Text.Json`。不覆盖 `jsoncheck-v0.6.0`。

### v0.6 范围（已发布）

v0.6 只交付 `--sort-keys`：仅与单文档 `--pretty` 同用，递归按解码后键名 Ordinal 稳定排序对象成员，数组不重排，重复键全保留，人类轨与 `result.pretty` 同源；缺 `--pretty`、多文件、与 `--get` 同现在读取前退出 **2**。v0.5 的 `--expect-type` 及更早能力保持不变。该版 Pointer 取最后值的偏差由 v0.6.1 纠正，不在 `jsoncheck-v0.6.0` 上改写。`--set`、`--diff`、JSON Schema、写回、规范化签名、man/completion 均不进入本标签。不覆盖 `jsoncheck-v0.5.0`。

### v0.5 范围（已发布）

v0.5 只交付 `--expect-type` 原文档根类型断言：六个小写取值、类型不符退出 **1** / `type_mismatch`、可选 `expected_type`、与单文档 `--pretty` 或 `--get` 分别组合、多文件逐份断言。v0.4 的 `--get`、v0.4.1 的路径退出码、v0.4.2 的非普通文件拒绝保持不变。JSON Schema、`--set`、`--diff`、写回、man/completion 均不进入本标签。不覆盖 `jsoncheck-v0.4.2`。

## v0.8.0 日常校验、脚本接入与终端输入输出

本包两任务为校验文件/标准输入的JSON配置（含多文件），以及读取JSON Pointer节点/逐条JSONL校验。保持RFC8259官方System.Text.Json解析、严格UTF8、64层实现上限、JSON前导BOM接受/JSONL记录BOM拒绝、根类型/重复键/Pointer优先级、JSONL逐条增量并flush与错误后继续、现有最大退出码汇总。无Schema/JSONC/查询语言/写回、无新的输入大小或记录数量阈值；版本0.8.0。

### 终端与输入

入口最外层独占接入已验收XUtils.Cli.StandardStreams，stdout/stderr独立路由，真Windows终端Unicode，重定向/Unix无BOM UTF8；不修改宿主代码页或模式，断管停止输出并返回1，避免框架异常栈。

重定向stdin保留原始字节：JSON整份读取后由同一严格UTF8检查，JSONL继续按LF原始字节增量分帧，不能用宽容StreamReader替换坏字节。真实Windows CONIN由共享Unicode reader读取，不再临时设置Console.InputEncoding/SetConsoleCP；JSON按UTF8表示送同一解析器，JSONL用标准UTF8 Encoder的有界文本流适配逐段送既有分帧器。跨256字符代理对保持，不能ReadToEnd后才处理第一条控制台JSONL。真实事件覆盖中文/长非BMP输入、EOF/CtrlC、JSONL未EOF先输出；二者不可用捕获管道冒称交互验收。默认取消行为保留，完整JSON未完成不造成功结果；JSONL已输出的完整记录不回滚。

### 文件与恢复

旧版EnsureRegularFile后再次ReadAllBytes/FileStream存在路径切换窗口，旧0.7.1 AOT已实证；当前按同一次打开的句柄核定类型并读取。Unix非阻塞只读打开，Windows只读句柄核定，保持普通文件链接、长路径、非法设备名/非普通文件3、缺失4/权限5等已发布分类。不能把静态FIFO负例冒称竞态覆盖，也不通过放宽错误码规避。逐文件/逐记录错误后恢复规则继续。仅产品内适配必要句柄操作，不借此造通用CoreSDK或改其他工具。

### 帮助与离线工件

根命令的 `--help` 说明 0 全部通过、1 校验未通过及 JSONL 继续处理，并列出退出码。字段和标准细节放完整手册。h/V 描述中文，全部示例有对应黑盒测试。帮助保留 pretty 仅单 JSON、sort 需 pretty、pretty/get 互斥、get 在 JSON 仅单文档而 JSONL 可多记录或多文件、stdin 不可混路径等适用限制。

新增平坦--completion <bash|zsh|pwsh>与--man，单独生成，不读stdin/文件、不抢completion/man位置文件；--消歧减号文件，旧./-file继续可用。工件不能与校验输入或显式业务选项/--json混合，false/重复工件错误2，帮助/版本照常短路。补全使用shell成熟文件/枚举API，只建议合法组合；不执行jsoncheck/候选/Pointer，不写profile，不输出配置值。Bash4+、标准zsh compinit、PowerShell7真实消费；不承诺未实跑macOS或所有终端模拟器。PowerShell零候选的宿主文件回退按事实记录，不用异常/伪造空候选规避。

### 固定门禁

双平台完整.NET Release、原生AOT零IL/编译警告、原工具smoke及实际AOT所有旧能力/两任务/当前帮助与man例/负例；WindowsCP936/65001×native/pwsh真实屏幕正负控制/独立stdout stderr/混合文件及UTF8精确管道/文件/原CP与模式；真CONIN短长输入/EOF/CtrlC/JSONL首记录增量；严格坏字节/BOM/NUL/CtrlZ与断管；普通文件/FIFO原子切换、权限/链接/长路径；三shell实际加载和man真实渲染。
### v0.8.0 实证与实施核对

旧安装0.7.1的CP936真屏幕帮助/中文文件结果/缺失错误正常，重定向结果已有UTF8，但帮助与缺失错误仍是CP936字节，严格UTF8失败；CP65001全部正常。原始坏字节与观察器严格解码失败均保留，不能将此说成旧Pathx同类屏幕乱码。真实CONIN连续采样另证：JSON值虽然正确，读取期间输入CP936被临时改65001，退出才还原；JSONL在CP936下中文取值/首记录增量失败。旧实施轮共享输出/真实Unicode输入已验证读取期间CP/模式不变；最新用例数量与绑定SHA见工作流验收manifest，非BMP glyph不由屏幕API证明。

Linux 下在普通文件与 FIFO 之间原子切换符号链接，分别验证 JSON 和 JSONL 读取不会阻塞。在同一打开句柄上核对文件类型并读取。保留静态 FIFO 测试，同时覆盖动态切换。Windows 使用 `FileShare.Read`，Unix 沿用 .NET 的共享建议锁。用独立进程验证独占时返回 5、共享可读、释放后恢复读取。

带--json的非法--expect-type和缺--get值旧版只有stderr文本，现使用已有usage错误报告，仍2、不新增error.code；未知选项原运行期已有usage JSON保持。物理--后文件参数先从argv摘出再追加为字面路径，前面的未知选项仍2，不因支持减号文件而把未知flag当缺文件4；./-file和普通completion/man路径不受影响。

PowerShell零候选会回退宿主文件补全，包括某些被过滤的选项前缀恰好匹配同名文件时。消费者单列该行为并确认结果是明确文件路径、不是非法选项；不使用异常、空CompletionResult或假数值规避，不称作完全无文件候选。原11条帮助功能例仍在旧黑盒中保留，当时-h改为8条真实用户例，分别实际执行。原黑盒摘要新增completed与异常保全，只有全流程完成才能算门禁通过；Linux socket夹具最初放在长路径触发AF_UNIX108字节限制的执行失败保留，后改任务私有短路径，未放宽断言。
### 参数与响应文件边界

首个位置参数即使恰好为 jsoncheck 或 jsoncheck.exe 仍是文件，不作为根命令标识丢弃；多文件、stdin互斥及工件互斥据完整参数判断。物理 -- 后按字面文件处理，不展开 @。分隔前的响应文件沿用 System.CommandLine 公开分词器、逐行空白/整行注释与 BOM 编码探测；嵌套路径仍相对进程工作目录。用显式栈检测活动路径循环，不新增深度硬限，每个规范化路径单次读取；普通文件链接仍可用，非普通文件、独占或不可读响应文件为用法错误2，不阻塞读取FIFO。
