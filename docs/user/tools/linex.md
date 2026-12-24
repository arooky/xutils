# linex · 统计文本行数和最长行

将下面两行保存到 `notes.txt`，不要额外添加空行。

```text
cat
hello
```

```console
$ linex notes.txt
files      1
lines      2
empty      0
nonempty   2
longest    5
longest_in notes.txt
```

`lines` 包含空行。这里最长的一行是 `hello`，长度为 5。统计多个文件时，从 `longest_in` 可以找到相应文件。要查文件占多少空间，改用 [sizex](sizex.md)。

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

## 按扩展名统计目录

在有 `src` 目录的项目根目录运行。下面的命令递归统计 C# 和 Markdown 文件。

```sh
linex --extensions cs,md --json src
```

查看 `result.items` 可以按路径顺序核对每个文件。重叠路径只计一次，硬链接的不同名称分别计数。扫描期间目录可能变化。如果某项无法读取，退出码为 1，成功统计的文件仍会保留。查看 `result.errors` 中的路径和原因，在目录稳定后重试。显式指定的根目录不存在或无权读取时，退出码分别为 4 和 5。

## 查看行长分布

```sh
linex --histogram notes.txt
```

通过分布判断超长行是偶发现象还是贯穿全文。

## 使用提示

省略路径时会统计当前目录。只想查看一份文件时，直接传入它的路径。

普通文件或通过管道送入的文本会分块统计。使用 `--longer-than` 时，命中的行号和长度仍需保存到输出。

Linux 下，如果路径经过符号链接再返回上一级目录，请保留原来的 `..`。例如 `link/../a` 和 `a` 可能是两个不同文件，Linex 会分别统计。

字节数、字符数和终端显示宽度可能不同。制表符和中文尤其值得单独核对。

[完整参数、结果与退出码](../../tools/linex.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
