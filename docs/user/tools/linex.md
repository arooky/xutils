# linex · 检查文本行数和行长

在 `notes.txt` 中写两行长短不同的文本。

```sh
linex notes.txt
```

`lines` 为 2，`longest` 给出最大行长，`longest_in` 标明对应的文件。

## 查看行长分布

```sh
linex --histogram notes.txt
```

通过分布判断超长行是偶发现象还是贯穿全文。

## 使用提示

省略路径时会统计当前目录。只想查看一份文件时，直接传入它的路径。

字节数、字符数和终端显示宽度可能不同。制表符和中文尤其值得单独核对。

[完整参数、结果与退出码](../../tools/linex.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
