# recentx · 找出最近写过的文件

只读扫描当前目录树，按修改时间从新到旧列出最多五个文件。

```sh
recentx --top 5 .
```

## 查看指定目录

在 `demo` 目录放入刚保存的 `notes.txt` 和 `app.log`。

```sh
recentx demo
```

按文件系统时间查看最近的变化。

## 按扩展名汇总

```sh
recentx --group-by extension demo
```

先看变化集中在哪类文件，再回到明细核对路径。

## 使用提示

复制、解压和构建都可能改变时间戳。需要确认代码提交时请用 [gitrecent](gitrecent.md)。

[完整参数、结果与退出码](../../tools/recentx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
