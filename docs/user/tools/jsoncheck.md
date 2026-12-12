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

## 使用提示

调用时省略文件会等待标准输入。只验证一份文档时，直接写出文件路径。

定位错误时区分 JSON 语法错误与节点不存在。逐行独立的 JSON 数据应明确选择 JSONL 输入。

[完整参数、结果与退出码](../../tools/jsoncheck.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
