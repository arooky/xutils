# jsoncheck · 检查配置能否作为 JSON 读取

把 `{"name":"demo","items":[1,2]}` 存为 UTF-8 文件 `config.json`。

```sh
jsoncheck config.json
```

看到 `valid` 表示语法通过，`root_kind` 会显示 `object`。解析成功不代表符合应用自己的配置规则。

## 读取一个字段

```sh
jsoncheck --get /name config.json
```

按 JSON Pointer 取出 name 的值，示例值为 demo。

## 一次检查多个字段

```sh
jsoncheck --assert /name --assert string:/name config.json
jsoncheck --json --assert object: --assert number:/items/0 config.json
```

第一条先检查 `name` 是否存在，再要求它是字符串。第二条要求整个配置是对象，且 `items` 第一项是数字。每个 `--assert` 给一条条件，可用 `object`、`array`、`string`、`number`、`boolean`、`null`。空指针指向根，键里的 `/` 写成 `~1`，`~` 写成 `~0`。例如键名 `a/b` 可用 `--assert /a~1b`。

值为 null 也算存在；用 `--assert null:/name` 才要求值就是 null。各条件按顺序报告，重复项也保留。缺失、重名歧义或类型不符时返回 1，其余条件仍会检查。`--json` 的 `result.assertions` 列出预期、实际类型和失败原因。`actual_type` 为字符串 `"null"` 表示找到了空值，为 JSON null 表示没有唯一匹配。语法、显式重复键检查或根类型检查失败时，不执行节点断言。

可检查多个文件，也可加 `--input-format jsonl` 逐行检查。取值、美化和排序请另行调用。未知类型或选项冲突返回 2，指针写法错误返回 3。[输出 Schema](../../schemas/jsoncheck-output.schema.json) 可用于逐行核对机器报告。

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

## 使用提示

调用时省略文件会等待标准输入。只验证一份文档时，直接写出文件路径。

定位错误时区分 JSON 语法错误与节点不存在。逐行独立的 JSON 数据应明确选择 JSONL 输入。

[完整参数、结果与退出码](../../tools/jsoncheck.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
