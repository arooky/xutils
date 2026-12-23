# diffline · 查看两份文本哪里变了

准备 `before.txt` 和 `after.txt`，把第二个文件中的一行换成新内容。

```sh
diffline before.txt after.txt
```

默认输出变化摘要。只改第二行时，`changed` 为 1，`first` 为 2。发现差异会返回 1。

## 让脚本读取比较结果

```sh
diffline --json before.txt after.txt
```

用结构化结果判断变化。不要把所有非零退出都当成文件打不开。

## 看懂重复行和移动段落

一段文字移到别处时，摘要通常显示一个删除块和一个新增块。遇到重复行时可能有多种同样短的对齐方式，程序沿用原有并列选择规则。`diffline -v before.txt after.txt` 可以查看每块的左右起始行。

## 比较较大的文本

程序会分块解码和处理空白，仍需保存两侧的行才能精确比较。算法工作区上限为 64 MiB，输入行、拼接缓冲和结果另有 1 GiB 估算预算。文件大小相同，行数和内容不同，所需内存也会不同。

遇到 `resource_limit` 时，可先缩小到有关的章节或时间段再比较。按 Ctrl+C 可取消读取或比较，取消时返回 `cancelled`。这两种情况均退出 1，不提供差异结果。

## 使用提示

先比较同一文件可验证输入能正常读取。再替换右侧文件，查看首处差异。

如果只关心原始字节是否一致，可改用 [hashx](hashx.md)。行比较与字节比较适合不同问题。

程序可以用 [JSON Schema](../../schemas/diffline-output.schema.json) 核对输出结构。遇到退出码 1 时，先读错误代码。只有 `different` 表示成功完成比较且存在差异。

[完整参数、结果与退出码](../../tools/diffline.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
