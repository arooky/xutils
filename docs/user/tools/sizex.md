# sizex · 定位占空间的大文件

在 `demo` 里放几个大小不同的文件。先查看目录总量，再定位具体文件。

```sh
sizex demo
```

选项缺值时按提示补齐参数，例如给 --top-files 指定条数。默认按逻辑长度统计，适合估计文件内容的总量。

## 找出最大的三个文件

```sh
sizex --top-files 3 demo
```

看榜单中的路径和大小。文件不足三个时只列实际结果。

## 从清单读取路径

只给一个 `-` 时，sizex 会等到输入结束，再一次性统计所有路径。在 Bash 或 Zsh 中可以把多个路径按行交给它。

```sh
printf '%s\n' demo . | sizex --json -
```

行清单接受 LF、CRLF 和无换行的末条，跳过空白行。路径本身含换行时可用 `find demo -type f -print0 | sizex --read0 --json -`。NUL 模式保留路径里的空白，空记录会使整批失败。每条路径最多 1 MiB，不含终止符或行模式的首行 BOM。路径还需符合系统限制。

负的 `--max-depth` 和 `--max-visited` 返回 2，并发数小于 1 或排除模式无效返回 3。这些错误都会在读取清单前报告。清单超限、读取失败和结果写入失败返回 1。管道写入失败时已收到的输出可能不完整，应丢弃。

## 在当前会话启用补全

选择当前使用的 Shell。以下命令会加载由本机 sizex 生成的脚本，请先确认程序来源可信。

```bash
source <(sizex --completion bash)
```

Zsh 需要先启用补全系统。如果已经初始化过，可省略第一行。

```zsh
autoload -Uz compinit && compinit -D
source <(sizex --completion zsh)
```

```powershell
sizex --completion pwsh | Out-String | Invoke-Expression
```

输入 `sizex --top-files 3 --top-by a` 后按 Tab 可补成 `allocated`。单独的 `--` 之后不再提示选项。补全脚本不会在按 Tab 时运行 sizex。

## 使用提示

目录链接默认只统计链接本身，即使输入以分隔符结尾。要统计目标目录，显式使用 `--follow`。

想了解文件系统分配的空间时可用 `--allocated`。稀疏文件等情况下它会与逻辑大小不同。

[完整参数、结果与退出码](../../tools/sizex.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
