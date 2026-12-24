# diffline · 定位两份文本的首处差异

在 `before.txt` 里分两行写入 `alpha` 和 `beta`。复制为 `after.txt`，只将第二行改成 `gamma`。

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

`changed` 表示修改了一行，`first` 指向第 2 行。要看每块差异的起始行，加 `-v`。

## 脚本如何区分差异和读取失败

```sh
diffline --json before.txt after.txt
```

两份文本相同时返回 0。发现差异时返回 1，`error.code` 为 `different`。仅凭退出码 1 无法判断比较是否完成，脚本还要读取错误码。字段定义见 [JSON Schema](../../schemas/diffline-output.schema.json)。

只关心原始字节是否相同时，用 [hashx](hashx.md)。

## 看懂重复行和移动段落

一段文字移到别处时，摘要通常显示一个删除块和一个新增块。遇到重复行时可能有多种同样短的对齐方式。`diffline -v before.txt after.txt` 可以查看每块的左右起始行。

## 比较较大的文本

程序分段保存和比较超长行，仍需保留两侧的行才能精确比较。公共行在两侧都唯一且顺序一致时，可以直接定位差异。重复行或段落移动可能需要更长时间。算法工作区上限为 64 MiB，输入行、分段缓冲和结果另有 1 GiB 估算预算。文件大小相同，行数和内容不同，所需内存也会不同。

遇到 `resource_limit` 时，可先缩小到有关的章节或时间段再比较。按 Ctrl+C 可取消读取、比较或准备输出，取消时返回 `cancelled`。这两种情况均退出 1，不提供差异结果。已经开始写出的报告会继续写完，底层读写阻塞时可能需要等待。

## 用文件传入参数

将参数写入 `args.rsp`，在命令行用 `@args.rsp` 读取。嵌套的文件名也从当前工作目录查找。Unix 先进入链接指向的目录再处理 `..`。要比较文件名本身以 `@` 开头的文件，请把 `@left.txt` 与 `@right.txt` 放在命令行的 `--` 后。

一次命令的响应文件合计最多 8 MiB、65,536 个分词、4,096 次引用。重复引用也计入，超限返回 2。遇到限制时可去掉重复引用、缩短清单或分批运行。

[完整参数、结果与退出码](../../tools/diffline.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
