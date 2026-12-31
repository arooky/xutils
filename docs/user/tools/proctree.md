# 用 proctree 查清一个程序由谁启动

只知道程序名时，可以先按名称查看。下面以查询程序自身为例，第二条还会向上显示启动它的程序。

```sh
proctree --name proctree
proctree --name proctree --ancestors
```

从目标所在行开始，按缩进看父子关系。方括号内是 PID。同名进程可能分别属于不同的树。已经知道进程号时，用 `--pid` 可以避免选错。

树中每个进程占一行。名称、路径和账户里的换行显示为 `\n`，制表符显示为 `\t`，反斜杠显示为 `\\`。Windows 路径中的分隔符也按此规则显示。按名称查找时请用原名。脚本可加 `--json` 读取原值。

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

全量查询中，每个 PID 只列一次。若快照中多个进程的父子关系成环，工具会将环内最小 PID 作为根，保留原父 PID，并为该环发出一次警告。按名称查询时，每个匹配仍独立展开，子树可能重叠。

这些查询只读取信息，各自采集的时间不同。名称可能重复，PID 也可能已换了主人。若目标已退出，按 PID 查询会返回 4。

## 只看一层子进程

```sh
proctree --name proctree --depth 1 --show memory
```

`--depth 0` 只列展示根，`--depth 1` 再列直接子进程。加上 `--ancestors` 后，层数从最外层祖先算起，若目标未显示，非静默文本会提示它位于更深层，JSON 的 `result.target_truncated` 为 `true`。增大或去掉 `--depth` 可查看目标。筛选后只为展示范围内的进程读取内存，同一拍的重叠节点共用一次读数。若进程在采集期间退出，节点仍可能出现，但内存等详情可能缺失。

## 选择要看的内容

```sh
proctree --name proctree -q
```

`-q` 每行只列一个 PID，包括展示范围内的子进程。默认文本和仅 PID 视图不额外读取账户、内存或可执行路径。想查看指定列可用 `--show path,memory,user`。默认的 `--json` 也只保留进程关系，既不采集命令行，也不附图。

## 只把进程关系和需要的列交给脚本

```sh
proctree --name proctree --json
proctree --name proctree --json --show memory --diagnostics
```

第一条的节点只有 `pid`、`ppid`、`name` 和 `children`。第二条加入内存字节数和节点的 `field_status`。精简模式跳过命令行，仅按 `--show` 查询指定列，仅在明确加上 `--format dot` 时生成图。需要逐行快照可加 `--watch --once`，持续观察时去掉 `--once`，按 Ctrl+C 停止。进程名仍可能含敏感信息。

从 `0.8.0` 起，`--json` 和监控的 JSONL 默认使用原来的 `--minimal` 形式，原开关仍可用。只要图时加 `--format dot`。确需沿用旧的全字段输出时使用 `--json --full`，不能再加 `--minimal`。完整视图会附图，Linux 还会读取可见进程的命令行。路径、账户名和参数可能包含私密信息，分享前请检查。

`available` 表示有值，`empty` 表示空字符串，`unavailable` 表示尝试取值但无法取得，`not_requested` 表示没有请求，`not_applicable` 表示平台不适用。完整 JSON 中 Linux 命令行无法读取时为 `null`，读到空内容才是 `""`。在文本树或 DOT 上使用 `--diagnostics` 时，说明写到标准错误，`-q` 可隐藏。

## 使用提示

父进程可能已退出，单个进程的详情也可能因权限不足而缺失。若系统枚举中途失败，整次快照会被丢弃。读取中断与名称未匹配都可能返回 1，可看 stderr 或 JSON 的 `error.code` 区分 `io_error` 和 `no_match`。枚举权限不足返回 5。持续监控会在下一拍重新查询。
