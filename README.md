# xutils

xutils 是一组用于 Windows 和 Linux 的命令行工具。你可以用它查找文件、分析日志、定位占用端口的进程，也可以把多条命令接成一条管道。30 个命令都能单独安装，提供中文帮助和 JSON 输出。

## 用法

整理路径时，`pathx` 只处理输入的文字，文件可以还不存在。

```console
$ pathx normalize 'draft/../report.csv'
report.csv
```

从网址中取出主机名。`urlx` 在本地解析网址，`jsoncheck` 从结果中读取指定字段。

```console
$ urlx --json 'https://example.org/docs?q=hello&lang=zh' | jsoncheck --get /result/host -
"example.org"
```

| 想做什么 | 运行 |
| --- | --- |
| 查出哪个进程在监听 TCP 8080 | `ownx 8080` |
| 找到当前目录中最近修改的 5 个文件 | `recentx --type file --top 5 .` |
| 查看当前仓库最近 5 次提交 | `gitrecent --limit 5` |

各命令的参数和示例见 `--help`。

## 安装

日常使用推荐通过包管理器安装和更新。第一次使用先按系统添加软件源。只需要一个命令时，指定它的包名即可。

| 系统 | 只安装 `ownx` | 安装整套 |
| --- | --- | --- |
| [Windows（Scoop）](docs/user/install.md#windows) | `scoop install xutils/ownx` | `scoop install xutils/xutils-all` |
| [Linux（APT）](docs/user/install.md#linux) | `sudo apt install xutils-ownx` | `sudo apt install xutils-all` |

要运行上面的网址示例，分别安装 `urlx` 和 `jsoncheck`。Windows 的包名以 `xutils/` 开头，Linux 的包名以 `xutils-` 开头。

临时使用或离线运行，可以在 [Releases](https://github.com/arooky/xutils/releases/latest) 选择 Windows x64 的 ZIP 或 Linux x64 的 tar.gz。按[便携包说明](docs/user/install.md#便携包)校验并解压，从 `bin` 目录运行。系统要求、更新和卸载见[安装指南](docs/user/install.md)。

## 命令一览

| 命令 | 用途 |
| --- | --- |
| `recentx` | 按时间查找最近改动的文件 |
| `sizex` | 统计文件和目录大小，按需查看磁盘占用 |
| `emptyx` | 列出空目录和零字节文件 |
| `newerx` | 比较两个文件或目录的修改时间 |
| `watchfile` | 监视文件变化，可在变化后运行命令 |
| `headx` | 根据文件头识别文件类型 |
| `hashx` | 计算文件哈希，核对文件和目录清单 |
| `encx` | 识别或转换文本编码和换行符 |
| `diffline` | 逐行比较两份文本，汇总差异 |
| `linex` | 统计行数、行长和文本大小 |
| `logx` | 筛选、合并和跟踪日志，按时间或字段统计 |
| `jsoncheck` | 校验 JSON 或 JSONL，按路径取值和比较结构 |
| `kvx` | 读取和比较配置，检查缺失、重复和类型错误 |
| `envx` | 查询环境变量和 PATH 条目 |
| `driftx` | 检查环境要求，比较两次环境快照 |
| `pathx` | 整理、转换和比较路径，按需解析实际文件位置 |
| `whichx` | 按 PATH 查找程序，核对同名文件的优先顺序 |
| `ownx` | 查找占用端口等资源的进程 |
| `pidofx` | 按进程名查找 PID |
| `proctree` | 查看进程树，追溯父进程 |
| `urlx` | 在本机拆分、编解码和重建网址 |
| `dnsx` | 查询 DNS 记录，比较解析结果 |
| `portcheck` | 检查指定的 TCP 或 UDP 目标是否可达 |
| `runx` | 记录命令输出和退出状态，比较两次运行结果 |
| `timex` | 测量命令运行时间，汇总多次测量结果 |
| `waitx` | 等待文件、服务或进程满足指定条件 |
| `retryx` | 按间隔或退避策略重试失败的命令 |
| `exitx` | 解释退出码，或运行命令后解释其退出状态 |
| `gitrecent` | 汇总近期提交，查看变更涉及的作者和文件 |
| `gitwhy` | 查找改动过某个文件或某行代码的提交 |

## 参与开发

报告问题时，请附上操作系统、工具版本、能复现问题的最短命令和预期结果。示例里的路径、日志和令牌请先脱敏。

修改命令前，先查阅对应的[工具设计](docs/tools/)。在仓库根目录运行 `python -B scripts/dev.py check` 检查开发环境，再按[构建与测试说明](docs/development/README.md)验证改动。修复缺陷时，请一并提供能重现问题的测试。

## 许可

xutils 采用 [MIT 许可](LICENSE)。随包提供的第三方组件各自适用原许可，许可文本和来源随工具一同分发。
