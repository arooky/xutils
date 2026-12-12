# headx · 识别一个文件的实际格式

准备一个带文件条目的 ZIP 压缩包 `demo.zip`。无需解压。

```sh
headx demo.zip
```

`Kind` 取自文件内容，`Size` 是文件大小。只需要类型可用 `headx -q demo.zip`。遇到 `unknown` 时，用 `headx --hex 16 demo.zip` 查看开头的字节。 文件扩展名只能提供线索。

## 查看压缩包内的条目

```sh
headx --entries demo.zip
```

先确认 `Kind` 是 `zip`，再查看识别出的条目，决定需要哪个文件。

## 使用提示

结构摘要有读取范围限制。仅识别出文件头，不能保证整个压缩包都能解压。

[完整参数、结果与退出码](../../tools/headx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
