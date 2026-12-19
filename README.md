# xutils

xutils 包含 30 个命令行工具，用于查找文件、分析日志、排查进程和检查开发环境。每个命令都能单独安装，也能用管道组合。

## 用法

**查看下载目录里最近修改的 10 个文件及其大小**

```sh
recentx --type file --top 10 -0 "$HOME/Downloads" | sizex --read0 -
```

`recentx` 按修改时间选出文件，`sizex` 逐个显示大小和路径。示例适用于 Bash 或 PowerShell 7.4 及以上版本。也可用 `.` 查询当前目录。

| 想查什么 | 命令 |
| --- | --- |
| 哪个进程在监听本机的 TCP 8080 端口 | `ownx 8080` |
| 谁启动了 `proctree` | `proctree --name proctree --ancestors` |
| 退出码 124 是什么意思 | `exitx 124` |

用 `--help` 查看参数和示例。脚本可以用 `ownx --json port 8080` 读取查询结果。查询未命中时返回 `1`，关键数据无权读取时返回 `5`。可加 `--diagnostics` 核对查询范围。

## 安装

公开下载和软件源尚未开放。已有便携包时，先[校验并完整解压](docs/user/install.md#便携包)。在解压目录中运行所装的命令，下面以 `whichx` 为例。

| 系统 | 查看版本 | 安装与更新 |
| --- | --- | --- |
| Windows 11 x64 | `.\bin\whichx.exe --version` | [Scoop](docs/user/install.md#windows) |
| Ubuntu 24.04、26.04 x64 | `./bin/whichx --version` | [APT](docs/user/install.md#ubuntu) |

## 命令一览

点命令名查看用法、示例和限制。

| 用途 | 命令 |
| --- | --- |
| 查找文件、比较时间和大小 | [`recentx`](docs/user/tools/recentx.md "按时间查找最近改动的文件") [`sizex`](docs/user/tools/sizex.md "统计文件和目录大小，按需查看磁盘占用") [`emptyx`](docs/user/tools/emptyx.md "列出空目录和零字节文件") [`newerx`](docs/user/tools/newerx.md "比较两个文件或目录的修改时间") [`watchfile`](docs/user/tools/watchfile.md "监视文件变化，可在变化后运行命令") |
| 识别文件类型、校验内容 | [`headx`](docs/user/tools/headx.md "根据文件头识别文件类型") [`hashx`](docs/user/tools/hashx.md "计算文件哈希，核对文件和目录清单") [`encx`](docs/user/tools/encx.md "识别或转换文本编码和换行符") |
| 比较文本、统计行数、筛选日志 | [`diffline`](docs/user/tools/diffline.md "逐行比较两份文本，汇总差异") [`linex`](docs/user/tools/linex.md "统计行数、行长和文本大小") [`logx`](docs/user/tools/logx.md "筛选、合并和跟踪日志，按时间或字段统计") |
| 检查配置和开发环境 | [`jsoncheck`](docs/user/tools/jsoncheck.md "校验 JSON 或 JSONL，按路径取值和比较结构") [`kvx`](docs/user/tools/kvx.md "读取和比较配置，检查缺失、重复和类型错误") [`envx`](docs/user/tools/envx.md "查询环境变量和 PATH 条目") [`driftx`](docs/user/tools/driftx.md "检查环境要求，比较两次环境快照") [`pathx`](docs/user/tools/pathx.md "整理、转换和比较路径，按需解析实际文件位置") [`whichx`](docs/user/tools/whichx.md "按 PATH 查找程序，核对同名文件的优先顺序") |
| 查询进程和资源占用 | [`ownx`](docs/user/tools/ownx.md "查找占用端口等资源的进程") [`pidofx`](docs/user/tools/pidofx.md "按进程名查找 PID") [`proctree`](docs/user/tools/proctree.md "查看进程树，追溯父进程") |
| 解析网址、查询 DNS 和检查端口 | [`urlx`](docs/user/tools/urlx.md "在本机拆分、编解码和重建网址") [`dnsx`](docs/user/tools/dnsx.md "查询 DNS 记录，比较解析结果") [`portcheck`](docs/user/tools/portcheck.md "检查指定的 TCP 或 UDP 目标是否可达") |
| 运行命令、计时、等待和重试 | [`runx`](docs/user/tools/runx.md "记录命令输出和退出状态，比较两次运行结果") [`timex`](docs/user/tools/timex.md "测量命令运行时间，汇总多次测量结果") [`waitx`](docs/user/tools/waitx.md "等待文件、服务或进程满足指定条件") [`retryx`](docs/user/tools/retryx.md "按间隔或退避策略重试失败的命令") [`exitx`](docs/user/tools/exitx.md "解释退出码，或运行命令后解释其退出状态") |
| 查看 Git 历史和代码归属 | [`gitrecent`](docs/user/tools/gitrecent.md "汇总近期提交，查看变更涉及的作者和文件") [`gitwhy`](docs/user/tools/gitwhy.md "查找改动过某个文件或某行代码的提交") |

## 开发

构建与测试见[开发指南](docs/development/README.md)。
