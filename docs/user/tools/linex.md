# linex · 检查文本行数和行长

在 `notes.txt` 中写两行长短不同的文本。

```sh
linex notes.txt
```

`lines` 为 2，`longest` 给出最大行长，`longest_in` 标明对应的文件。

## 从工具输出中读取一组路径

在已有文本文件的练习目录中运行。下面的 Bash 命令逐个传入以 NUL 结尾的 UTF-8 路径，文件名里可以有空格或换行。

```sh
find . -type f -name '*.txt' -print0 | linex --files0-from - --json
```

也可读取用相同方式生成的清单文件，路径按当前工作目录解析。

```sh
linex --files0-from paths.bin --json
```

清单不能为空项，最后一项也要以 NUL 结束。写清单时不要加 BOM，Linex 会把它当成文件名的一部分。若生产方没有输出任何字节，统计结果是零个文件。重复路径仍会去重。不要再加位置参数。清单中的 `-` 是文件名，直接运行 `linex -` 才读取文本。


## 查看行长分布

```sh
linex --histogram notes.txt
```

通过分布判断超长行是偶发现象还是贯穿全文。

## 使用提示

省略路径时会统计当前目录。只想查看一份文件时，直接传入它的路径。

字节数、字符数和终端显示宽度可能不同。制表符和中文尤其值得单独核对。

[完整参数、结果与退出码](../../tools/linex.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
