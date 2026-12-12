# pidofx · 按名称查找进程号

用当前查询程序测试名称匹配，再换成你关心的程序名。

```sh
pidofx pidofx
```

一个名称可以对应多行 PID。查询后进程可能退出，系统也可能重用 PID。结合 `--started` 和 `--paths` 核对目标。

## 同时查看父进程信息

```sh
pidofx --parent pidofx
```

通过父进程区分不同来源的同名程序。

## 使用提示

两条示例各自启动一个新进程，PID 通常不同。查看完整层级可用 [proctree](proctree.md)。

[完整参数、结果与退出码](../../tools/pidofx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
