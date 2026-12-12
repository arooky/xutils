# proctree · 查看一个程序的父子关系

示例选取查询程序自身，换成正在运行的程序名即可查看目标。

```sh
proctree --name proctree
```

定位名称匹配的子树。

## 沿父进程向上查看

```sh
proctree --name proctree --ancestors
```

查看启动它的终端或其他上层进程。

## 使用提示

这是采集时的快照。父进程可能已退出，进程号也可能被重复使用。

[完整参数、结果与退出码](../../tools/proctree.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
