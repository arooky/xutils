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

## 从名称或监听端口查到进程树

已知程序名时可先用 [pidofx](pidofx.md) 查看进程号和可执行路径。已知本机 TCP 监听端口时可用 [ownx](ownx.md) 查监听者。以下示例假设程序名为 `python` 或服务监听 8080。任选一个入口，换成实际名称或端口。

```sh
pidofx --paths python
ownx 8080
```

核实输出中的名称和 PID。假设选定的 PID 为 1234，查看其启动来源与子树。

```sh
proctree --pid 1234 --ancestors --show path
```

这些查询只读取信息，各自采集的时间不同。名称可能重复，PID 也可能已换了主人。若目标已退出，按 PID 查询会返回 4。

## 选择要看的内容

```sh
proctree --name proctree -q
```

`-q` 每行只列一个 PID，包括展示范围内的子进程。默认文本和仅 PID 视图不额外读取账户、内存或可执行路径。想查看指定列可用 `--show path,memory,user`。机器输出 `--json` 总是包含全部字段和 DOT，也可能含命令行参数，分享前请检查内容。

## 使用提示

父进程可能已退出，单个进程的详情也可能因权限不足而缺失。若系统枚举中途失败，整次快照会被丢弃。读取中断与名称未匹配都可能返回 1，可看 stderr 或 JSON 的 `error.code` 区分 `io_error` 和 `no_match`。枚举权限不足返回 5。持续监控会在下一拍重新查询。

[完整参数、结果与退出码](../../tools/proctree.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
