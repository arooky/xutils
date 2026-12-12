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

## 使用提示

先比较同一文件可验证输入能正常读取。再替换右侧文件，查看首处差异。

如果只关心原始字节是否一致，可改用 [hashx](hashx.md)。行比较与字节比较适合不同问题。

程序可以用 [JSON Schema](../../schemas/diffline-output.schema.json) 核对输出结构。遇到退出码 1 时，先读错误代码。只有 `different` 表示成功完成比较且存在差异。

[完整参数、结果与退出码](../../tools/diffline.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
