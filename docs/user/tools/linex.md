# 用 linex 统计文本行数和最长行

## 找出哪一行太长

把下面两行保存为 UTF-8 文件 `notes.txt`。最后一行的 `e` 和组合重音 U+0301 分别占一个 Unicode 标量。保留这两个字符，不要合并成 `é`。

```text
A中😀
中😀é
```

```console
$ linex --longer-than 3 notes.txt
notes.txt:2 4
```

第二行长 4，第一行刚好长 3，不会命中。行号从 1 开始。中文和这个表情各计一，末尾没有换行也算一行。查超过 120 个标量的行，改用 `linex --longer-than 120 notes.txt`。没有命中时不输出内容，退出码为 0。

只想找最长的一行，用 `linex -v notes.txt`，摘要显示 `longest_at notes.txt:2`。多个文件并列时，按明细顺序取第一个包含该长度的文件，再取其中最早的一行。空文件显示“无行”，只有一个换行符的文件有一行，长度为零。

脚本用 `linex --json notes.txt` 读取 `result.longest_at` 中的 `path`、`line` 和 `length`。没有行时该值为 `null`。摘要的 `longest_in` 和 JSON 的 `longest_path` 在长度为零时仍取排序首项，可能是空文件。定位实际存在的行请看 `longest_at`。

## 统计总行数

另取一个练习目录，将下面两行保存到 `notes.txt`，不要额外添加空行。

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

Linux 在筛选扩展名前检查目录项名称。遇到非 UTF-8 名称时，Linex 跳过该项，保留其余统计并返回 1。查看 `result.errors` 中的 `invalid_encoding` 记录，名称解码失败时 `path` 指向所在目录，文件内容解码失败时指向文件。请先核对原始名称。文件名中合法的 `�`（U+FFFD）可以正常统计。

## 查看行长分布

```sh
linex --histogram notes.txt
```

通过分布判断超长行是偶发现象还是贯穿全文。

## 使用提示

省略路径时会递归统计当前目录。只查看一份文件时直接传入路径。读取管道文本时显式写 `-`，例如 `linex --longer-than 120 -`。

普通文件或通过管道送入的文本会分块统计。使用 `--longer-than` 时，命中的行号和长度仍需保存到输出。

Linux 下，如果路径经过符号链接再返回上一级目录，请保留原来的 `..`。例如 `link/../a` 和 `a` 可能是两个不同文件，Linex 会分别统计。

字节数、字符数和终端显示宽度可能不同。制表符和中文尤其值得单独核对。
