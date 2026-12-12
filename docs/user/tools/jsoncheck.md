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

## 使用提示

调用时省略文件会等待标准输入。只验证一份文档时，直接写出文件路径。

定位错误时区分 JSON 语法错误与节点不存在。逐行独立的 JSON 数据应明确选择 JSONL 输入。

[完整参数、结果与退出码](../../tools/jsoncheck.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
