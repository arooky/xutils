# 用 jsoncheck 校验 JSON 并提取字段

用 `jsoncheck -h` 快速查看检查和取值示例。用 `jsoncheck --help` 查完整选项和退出码。处理逐行日志时，先[校验原文再统计](../tasks.md#查看这次运行里哪个服务最常出现)。空行也会导致校验失败。

将下面一行保存为 UTF-8 文件 `config.json`。

```json
{"name":"demo","items":[1,2]}
```

先运行 `jsoncheck config.json`。看到 `valid` 和 `root_kind  object`，说明语法正确，根节点是对象。要确认应用所需的字段也存在，再检查具体位置。

## 读取一个字段

```console
$ jsoncheck --get /name config.json
"demo"
```

`/name` 是 JSON Pointer。结果保留 JSON 的双引号。读数组第一项用 `/items/0`。如果省略文件名，程序会等待标准输入。

| 接下来要做什么 | 查看 |
| --- | --- |
| 同时检查多个字段的存在和类型 | [节点断言](#一次检查多个字段) |
| 找出一批日志中缺字段的记录 | [逐行检查 JSONL](#在一批-jsonl-中查缺失值和类型变化) |
| 反复使用同一组条件 | [规则文件](#对多批日志复用同一组检查) |
| 确认升级后字段结构有何变化 | [结构比较](#比较升级前后的配置结构) |
| 查看语法报错位置或处理长记录 | [错误定位与输入限制](#检查长值和定位错误) |

## 查出重复键

将 `{"x\u001b[31m":1,"x\u001b[31m":2}` 保存为 `dup.json`，运行 `jsoncheck --duplicate-keys dup.json`。第二次出现的键使检查返回 1。消息、指针和键名里的 ESC 显示为 `\x1b`，如果原键名中写的是反斜杠和 `x1b`，则会看到两个反斜杠后跟 `x1b`。用 `--json` 读取 `result.duplicates` 中的原始键名和指针。`column` 始终指向原文中这个键的开引号，按 UTF-8 字节从 1 计数。

## 一次检查多个字段

```sh
jsoncheck --assert /name --assert string:/name config.json
jsoncheck --json --assert object: --assert number:/items/0 config.json
```

第一条先检查 `name` 是否存在，再要求它是字符串。第二条要求整个配置是对象，且 `items` 第一项是数字。每个 `--assert` 给一条条件，可用 `object`、`array`、`string`、`number`、`boolean`、`null`。空指针指向根，键里的 `/` 写成 `~1`，`~` 写成 `~0`。例如键名 `a/b` 可用 `--assert /a~1b`。

值为 null 也算存在；用 `--assert null:/name` 才要求值就是 null。各条件按顺序报告，重复项也保留。缺失、重名歧义或类型不符时返回 1，其余条件仍会检查。`--json` 的 `result.assertions` 列出预期、实际类型和失败原因。`actual_type` 为字符串 `"null"` 表示找到了空值，为 JSON null 表示没有唯一匹配。语法、显式重复键检查或根类型检查失败时，不执行节点断言。

可检查多个文件，也可加 `--input-format jsonl` 逐行检查。取值、美化和排序请另行调用。未知类型或选项冲突返回 2，指针写法错误返回 3。[输出 Schema](../../schemas/jsoncheck-output.schema.json) 可用于逐行核对机器报告。

## 在一批 JSONL 中查缺失值和类型变化

将下面三行保存为 UTF-8 文件 `events.jsonl`，不要加 BOM。每行是一条独立记录。

```jsonl
{"ok":true}
{"ok":"yes"}
{}
```

```sh
jsoncheck --input-format jsonl --quality --assert boolean:/ok --sample-limit 5 events.jsonl --json
```

这条命令输出一份报告并返回 1。三条记录中第一条通过，第二条的 `/ok` 是字符串，第三条缺少这个字段。`result.pointers[0]` 中的 `passed`、`type_mismatches` 和 `missing` 都是 1。`types` 中布尔值和字符串各 1 个。样本的 `record_line` 分别是 2 和 3。去掉 `--json` 直接阅读中文摘要，`-q` 仅输出 `valid` 或 `invalid`。

- `--assert` 每次检查一个指针，报告中每个指针只能声明一次。`--assert /ok` 只看是否存在，`null` 也算存在。不写断言时统计整行的根类型。`--expect-type object` 和 `--duplicate-keys` 可以先筛出根类型不符和键名重复的记录。未通过前置检查的行不会误计为字段缺失。
- `invalid` 按失败行数计。同一行两个字段不合格，计一条失败记录、两个问题。`samples` 依次保留前 10 个问题，`--sample-limit` 可设为 0 至 100。0 只留统计，`omitted` 表示未展示的问题数。
- 支持多个文件，也可省略文件或单独传 `-` 读标准输入。`source_index` 按输入顺序从 1 开始，物理行号在新文件从 1 重新计数。空文件的报告是零条，空行算语法错误。文件读取失败计入 `input_errors`，该样本的行号为空，后续文件继续处理。
- 数据按行处理，到输入结束输出一份汇总。只统计根类型时可分块读取。需要完整记录时，内存受最长单行影响。遇到超出连续数组长度的记录，会在 `oversized_records` 单独计数并继续。样本只显示输入序号、行号、你声明的指针和错误码。即使 `-v` 也不摘录原行。指针里可能有敏感的键名，分享报告前请核对。
- 全部通过返回 0，语法、重复键、根类型或断言检查失败返回 1。用法错误返回 2，非法编码、路径或指针返回 3，缺少文件返回 4，权限不足返回 5。混合失败取最大退出码。
- 必须显式使用 `--input-format jsonl`。逐行核对结构时单独使用 `--baseline`。质量汇总不能同时取值、美化、比较结构、生成手册或补全。

## 对多批日志复用同一组检查

把下面的内容保存为 UTF-8 文件 `rules.json`。整批至少要有一行。每行须为对象，键名不能重复。每行的 `service` 只能为 `api` 或 `web`，`status` 须为数字，`msg` 须为非空字符串。

```json
{
  "schema": "jsoncheck.rules.v1",
  "expect_type": "object",
  "duplicate_keys": true,
  "assertions": ["string:/service", "number:/status", "string:/msg"],
  "min_records": 1,
  "non_empty": ["/msg"],
  "enums": {"/service": ["api", "web"]}
}
```

将下面四行保存为无 BOM 的 UTF-8 文件 `requests.jsonl`。

```jsonl
{"service":"api","status":503,"msg":"重试"}
{"service":"api","status":503,"msg":"重试"}
{"service":"api","status":200,"msg":"完成"}
{"service":"web","status":503,"msg":"重试"}
```

```sh
jsoncheck --input-format jsonl --quality --rules rules.json requests.jsonl
jsoncheck --input-format jsonl --quality --rules rules.json --sample-limit 0 --json requests.jsonl
```

两次都应通过 4 条，返回 0。换一批文件只需替换最后的路径，也可以一次给多个路径，或单独用 `-` 读管道。将任意一行的 `503` 改成 `"503"` 再检查，退出码变成 1，`/status` 的类型不符增加一次。

再试两种失败。把某行的 `service` 改成 `"API"`，同时把 `msg` 改成 `""`。这一行只算一次失败，两个字段分别增加一次 `enum_mismatches` 和 `empty_strings`。换成空文件，`records` 和 `invalid` 都是 0，但 `min_records_met` 为 false，仍返回 1。脚本请检查退出码或 `ok`。

从 0.13 升级时，原有规则无需修改，空输入默认仍通过。三个新字段可分别选用，旧程序遇到它们会返回 3。只有启用时才增加对应的报告字段。

- `min_records` 是非负整数，最多 9223372036854775807，按所有文件的物理行合计。空行和坏行都计入总数，也会各自报错。
- `non_empty` 列出不能是空串的指针，空格不会被去掉。`enums` 为每个指针列出至少一个不同的字符串，区分大小写。指针和同一列表中的值均不能重复。
- 两种检查都要先在 `assertions` 写 `string:/字段`，根字符串写 `string:`，再用 `/字段` 或根指针 `""` 引用。缺键、同名键和 null 分别计为缺失、歧义和类型不符。同一字段先判空串，再判枚举，只计首个失败原因。报告不列出实际值或可选值。

即使规则没有单独声明 `level`，上面的重复键检查也会拦下同一对象中的两个 `level`。`level`、`time` 等可选字段的格式由 Logx 检查。

只在 Jsoncheck 成功后把**同一份原始日志**交给 [Logx](logx.md)。在 Bash 和 PowerShell 7 中，`&&` 会在检查非零时停止。示例按服务分组得到 api 3 条、web 1 条。

```sh
jsoncheck --input-format jsonl --quality --rules rules.json requests.jsonl && logx --input-format jsonl --stats --group-by service requests.jsonl
```

- 必填 `schema` 和 `assertions`。每个字符串沿用 `--assert` 写法，按顺序检查 1 至 256 个不同的指针，每个至多 64 段。空字符串检查根是否存在。`expect_type` 和 `duplicate_keys` 可省略，默认不限根类型、不开启全局重复键检查。此时指向重名成员仍算歧义。
- 规则文件最多 64 KiB，可带一个开头 BOM。只能用一个本地普通文件，文件名以减号开头时写成 `./-rules.json` 这样的路径。不接受 stdin、未知或重复成员、注释、尾逗号、文件包含或引用。不得同时传 `--assert`、`--expect-type` 或 `--duplicate-keys`。样本数量在调用时设置。
- 用法冲突返回 2，规则无效或超限返回 3，文件不存在返回 4，无法读取返回 5。规则失败时不会读取日志，`--json` 的 `result` 为 null。可查阅[规则格式](../../schemas/jsoncheck-rules.schema.json)和 `jsoncheck --help` 中的退出码。

## 比较升级前后的配置结构

把下面两行分别存为 `before.json` 和 `after.json`。

```json
{"api":{"id":1,"tags":["稳定"]}}
```

```json
{"api":{"id":"1","tags":[],"ready":true}}
```

```sh
jsoncheck diff before.json after.json --structure
jsoncheck diff before.json after.json --structure --pointer /api --json
```

第一条会显示三处变化。第二条只比较两边的 `/api`，在 `result.changes` 中返回相同的绝对路径和类型。

```text
结构不同，共 3 处变化
类型变化 "/api/id"  number -> string
新增 "/api/ready"  - -> boolean
缺失 "/api/tags/0"  string -> -
```

对象忽略键顺序，数组按下标比较。新增、缺失和类型变化只报告对应子树的第一处变化。数字从 1 变成 2、布尔值从 true 变成 false 都不会产生差异。输出隐藏值，仍会展示路径中的键名。只关心结论时加 `-q`，输出 `equal` 或 `different`。

结构相同返回 0，有变化返回 1。子树仅一边存在也算变化。两边都找不到、路径有歧义、子树内含重复键或文档无效时返回 3。文件找不到返回 4，权限不足返回 5。比较要求两个文件，不接受标准输入或 JSONL。只写 `jsoncheck diff` 仍校验名为 `diff` 的文件。

## 用一份基准检查一批文档

沿用上面的两个文件。把它们的内容各占一行存为 `rows.jsonl`，再运行以下示例。

```sh
jsoncheck --baseline before.json before.json after.json --json
jsoncheck --baseline before.json --input-format jsonl --pointer /api rows.jsonl
```

两次都会报告第一项相同、第二项不同。基准必须是一份普通 JSON，所选节点必须存在。默认按完整文档读取待查文件。逐行检查需写 `--input-format jsonl`，每行必须是独立的 JSON，不能有 BOM 或空行。可省略待查文件，从标准输入读取。

`--json` 每项输出一行，`source` 是待查文件，`record_line` 是 JSONL 行号，`result.changes` 列出路径和类型。检查有问题的输入时请留意 `error.code`，无效输入的 `result` 为 null。坏行不会阻止后续比较，进程返回各项最大的退出码。文件名和键名仍可能敏感。

## 检查长值和定位错误

沿用上面的 `config.json`。第二条命令使用上文的 `events.jsonl`。

```sh
jsoncheck --json -v config.json
jsoncheck --input-format jsonl --json events.jsonl
```

第一条命令把报告写到标准输出，语法错误的摘录写到标准错误。`line` 和 `column` 从 1 开始，列按原行的 UTF-8 字节计算。中文和表情可能占多个字节。摘录最多保留 256 个原始字节，`...` 表示省略。错误位置已移出缓存时只显示位置。摘录可能含敏感内容，用 `-q` 可以关闭它。

普通语法检查、根类型检查和第二条命令都能分块处理长字符串值与数字。根对象的键名要保留用于统计。逐行读取时，空行和开头有 BOM 的行无效。每条结果带 `record_line`，坏行后继续。合法 JSON 文档可以带一个开头 BOM，`bytes` 不计这个 BOM。JSONL 的 `bytes` 不计行尾 LF 或 CRLF。

从管道读取整份 JSON 时，请让上游关闭写端。发现语法错误后还要统计完整字节数并检查余下的编码。已能确定 UTF-8 非法时会提前返回 3。若希望上游保持打开时就看到每条结果，使用 JSONL 并在每条记录后写入换行符。

取值、美化、检查重复键、断言子节点、检查字符串内容和比较结构都要保存完整文档或单条记录。超出连续数组可表示的长度会返回 3 和 `input_too_large`。可以拆成独立记录，或只检查语法。实际能处理的大小还取决于可用内存。

## 用文件传入参数

将参数写入 `args.rsp`，在命令行用 `@args.rsp` 读取。嵌套的文件名也从当前工作目录查找。Unix 先进入链接指向的目录再处理 `..`。`--` 后以 `@` 开头的命令行参数仍是要检查的 JSON 文件路径。

一次命令的响应文件合计最多 8 MiB、65,536 个分词、4,096 次引用。重复引用也计入，超限返回 2。遇到限制时可去掉重复引用、缩短清单或分批运行。
