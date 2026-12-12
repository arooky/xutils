# proctree · 查看一个程序的父子关系

示例选取查询程序自身，换成正在运行的程序名即可查看目标。

```sh
proctree --name proctree
```

缩进反映父子层级。同名进程可能有多棵子树，确认 PID 后可用 `--pid` 限定目标。

## 沿父进程向上查看

```sh
proctree --name proctree --ancestors
```

查看启动它的终端或其他上层进程。

## 使用提示

这是采集时的快照。父进程可能已退出，进程号也可能被重复使用。

[完整参数、结果与退出码](../../tools/proctree.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
