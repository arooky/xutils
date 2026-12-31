# 用 diffline 定位两份文本的首处差异

准备两份文本，每个字母独占一行。`before.txt` 依次写入 A、B、C、D，`after.txt` 依次写入 A、X、Y、Z、D。

```console
$ diffline before.txt after.txt
identical  false
left       before.txt
right      after.txt
added      0
deleted    0
changed    1
first      2
```

`added`、`deleted`、`changed` 分别统计新增、删除和修改的连续差异块。这里把 B、C 两行换成了 X、Y、Z 三行，整段只算一次修改，所以 `changed` 是 1。`first` 表示首处差异在左侧从第 2 行开始。

加 `-v` 查看每块的左右起始行。加 `--json` 后，第一块的 `left_count` 是 2，`right_count` 是 3。

摘要和错误提示会把路径中的换行显示成 `\n`，把反斜杠显示成 `\\`，方向控制符也会转义。这样 `left` 和 `right` 各占一行。需要把文件名交给下一条命令时，请从 JSON 解码后的 `result.left` 和 `result.right` 取原路径。

## 脚本如何区分差异和读取失败

```sh
diffline --json before.txt after.txt
```

两份文本相同时返回 0。发现差异时返回 1，`error.code` 为 `different`。仅凭退出码 1 无法判断比较是否完成，脚本还要读取错误码。字段定义见 [JSON Schema](../../schemas/diffline-output.schema.json)。

## 末尾换行和额外空行

让 `before.txt` 只含三个字节 `abc`，末尾没有换行。依次把下表中的内容写入 `copy.txt`，每次运行这两条命令。

```sh
diffline --json before.txt copy.txt
hashx compare before.txt copy.txt
```

表中 `\n` 表示换行符 LF，`\r\n` 表示回车换行 CRLF，`\xFF` 表示单个十六进制字节 FF。括号内是退出码。

| `copy.txt` 内容 | `diffline` 按行比较 | [hashx](hashx.md) 核对原始字节的摘要 |
|---|---|---|
| `abc` | 相同（0） | `equal`（0） |
| `abc\n` | 相同（0） | `not equal`（1） |
| `abc\r\n` | 相同（0） | `not equal`（1） |
| `abc\n\n` | 第 2 行新增一个空行（1） | `not equal`（1） |
| `abc\xFF` | UTF-8 解码失败，`error.code` 为 `invalid_encoding`，`result` 为 `null`（3） | `not equal`（1） |

`diffline` 用换行符分行，比较时只看行内的文字。第一个换行符结束 `abc` 这一行，第二个才结束一个空行。因此 `abc\n\n` 只多一个新增块，`added` 为 1。

## 看懂重复行和移动段落

一段文字移到别处时，摘要通常显示一个删除块和一个新增块。遇到重复行时可能有多种同样短的对齐方式。`diffline -v before.txt after.txt` 可以查看每块的左右起始行。

## 比较较大的文本

程序分段保存和比较超长行，仍需保留两侧的行才能精确比较。公共行在两侧都唯一且顺序一致时，可以直接定位差异。重复行或段落移动可能需要更长时间。算法工作区上限为 64 MiB，输入行、分段缓冲和结果另有 1 GiB 估算预算。文件大小相同，行数和内容不同，所需内存也会不同。

遇到 `resource_limit` 时，可先缩小到有关的章节或时间段再比较。按 Ctrl+C 可取消读取、比较或准备输出，取消时返回 `cancelled`。这两种情况均退出 1，不提供差异结果。已经开始写出的报告会继续写完，底层读写阻塞时可能需要等待。

## 用文件传入参数

将参数写入 `args.rsp`，在命令行用 `@args.rsp` 读取。嵌套的文件名也从当前工作目录查找。Unix 先进入链接指向的目录再处理 `..`。要比较文件名本身以 `@` 开头的文件，请把 `@left.txt` 与 `@right.txt` 放在命令行的 `--` 后。

一次命令的响应文件合计最多 8 MiB、65,536 个分词、4,096 次引用。重复引用也计入，超限返回 2。遇到限制时可去掉重复引用、缩短清单或分批运行。
