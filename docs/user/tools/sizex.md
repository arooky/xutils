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

Unix 下，若目录参数含有 `link/../data` 这类路径，子目录和文件榜单会保留链接后的 `..`。按原路径重新打开即可，提前折叠这些分量可能会找到其他同名文件。

有多个子目录时，用 `sizex --jobs 4 demo` 同时读取最多四个目录。默认串行。每次最多同时读取 64 个目录，更大的正整数仍可用。搭配 `--follow` 和正数 `--max-visited` 时按文件名顺序逐层深入，保证先访问的目录不受任务完成顺序影响。

大目录会分批读取。扫描期间增删文件可能影响结果，需要可重复的统计时，请在目录内容稳定后运行。子目录中途读取失败时，该目录仍计入目录数，已读到的部分文件不计入大小和榜单。检查退出码 1 和 JSON 中的 `paths[].errors` 可找到跳过的路径。

## 从清单读取路径

只给一个 `-` 时，sizex 会先读完整份清单，按输入顺序检查所有顶层路径，再分块统计。在 Bash 或 Zsh 中可以把多个路径按行交给它。

```sh
printf '%s\n' demo . | sizex --json -
```

行清单接受 LF、CRLF 和无换行的末条，跳过空白行。路径本身含换行时可用 `find demo -type f -print0 | sizex --read0 --json -`。NUL 模式保留路径里的空白，空记录会使整批失败。每条路径最多 1 MiB，不含终止符或行模式的首行 BOM。路径还需符合系统限制。

清单按字节切分，不检查 UTF-8。Unix 上包含非 UTF-8 字节的文件名可用 NUL 模式传递，人类轨保留原字节。[JSON 输出](../../schemas/sizex-output.schema.json)会把无效字节替换为 U+FFFD，不能用来还原原文件名。Windows 建议用 UTF-8 输入。

小清单通常不需要临时文件。清单记录含长度超过 1 MiB、结果与警告超过 4 MiB 或路径超过 4096 个时，相应数据会转存到系统临时目录。请按清单和结果的大小预留磁盘空间。单个大目录的遍历、子目录明细和硬链接去重仍可能占用较多内存。正常结束会清理临时文件，强制结束可能留下 `sizex-` 开头的目录。

重复路径逐项保留。`--sort` 按逻辑字节降序排列，大小相同的路径保持输入顺序。`--json` 始终输出一份汇总。顶层路径不存在时返回 4，整批没有统计结果。遍历中跳过子项时返回 1，保留部分统计，错误见 `paths[].errors`。

负的 `--max-depth` 和 `--max-visited` 返回 2，并发数小于 1 或排除模式无效返回 3。这些错误都会在读取清单前报告。单条超限、读取失败、暂存失败和结果写入失败返回 1。管道写入失败时已收到的输出可能不完整，应丢弃。

## 在当前会话启用补全

先确认本机的 sizex 来源可信。按当前 Shell 选择一段命令。可先单独运行 `sizex --completion bash`、`sizex --completion zsh` 或 `sizex --completion pwsh` 查看脚本内容。

```bash
source <(sizex --completion bash)
```

Zsh 需要先启用补全系统。如果已经初始化过，可省略第一行。

```zsh
autoload -Uz compinit && compinit -D
source <(sizex --completion zsh)
```

```powershell
$xutilsCompletion = sizex --completion pwsh
if ($LASTEXITCODE -eq 0) { . ([scriptblock]::Create($xutilsCompletion -join "`n")) }
```

输入 `sizex --top-files 3 --top-by a` 后按 Tab 可补成 `allocated`。单独的 `--` 之后不再提示选项。补全脚本不会在按 Tab 时运行 sizex。

## 使用提示

目录链接默认只统计链接本身，即使输入以分隔符结尾。要统计目标目录，显式使用 `--follow`。

想了解文件系统分配的空间时可用 `--allocated`。稀疏文件等情况下它会与逻辑大小不同。

[完整参数、结果与退出码](../../tools/sizex.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
