# watchfile · 观察一个目录里的变化

新建 `demo` 目录。每次启动下方命令后，在另一个终端或编辑器里于 8 秒内保存一次 `demo/notes.txt`。

```sh
watchfile demo --once --timeout 8s
```

收到第一批变化就退出。没有变化时超时退出，返回 124。

## 只关心文本文件

```sh
watchfile demo --ext txt --once --timeout 8s
```

只改 log 文件不会满足这个筛选条件。保存 txt 文件才会看到对应的文件变化。

## 使用提示

等待期间没有输出很正常。`--once` 收到第一批事件就退出。加上 `--then` 才会执行外部命令，请先用 `--dry-run` 演练。

不同编辑器可能先写临时文件再重命名。一次保存可能产生多条事件。示例不执行后续命令。

[完整参数、结果与退出码](../../tools/watchfile.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
