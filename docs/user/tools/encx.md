# encx · 排查文本乱码和换行差异

将“你好，世界”保存为 UTF-8 文件 `notes.txt`。下面两次检查都只读。

```sh
encx notes.txt
```

先看 `Encoding`（编码）、`BOM`（字节顺序标记）和 `Newline`（换行形式）。

## 检查是否符合项目要求

```sh
encx --expect-encoding utf-8 notes.txt
```

通过表示符合本次指定的编码要求。

## 使用提示

默认检查不会改写文件。要转换时先看 `encx convert --help`，用副本和 `--dry-run` 核实源编码。

看到参数错误时，直接用文件名做只读检查。文件名以减号开头或与操作同名时可用 `encx -- 文件名`。用 `encx --help` 查看操作列表。

文本太短或仅有 ASCII 字符时，可能有多种兼容解释。先核实来源再考虑转码，保留原件。

[完整参数、结果与退出码](../../tools/encx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
