# 用 sizex 找出目录里最大的文件

先查目录总量，再根据要传输的数据量或磁盘占用选择榜单。把 `demo` 换成要检查的目录。

```sh
sizex demo
sizex --top-files 3 demo
sizex --allocated --top-files 3 --top-by allocated demo
```

第一条显示目录中文件的逻辑长度总和。第二条按逻辑长度列出最大的三个文件，不足三个就列出全部。第三条显示文件系统分配的空间总量，并按分配空间排名。

只加 `--allocated` 会改变汇总口径，榜单仍按逻辑长度排序。要切换排名依据，还要加 `--top-by allocated`。稀疏文件的逻辑长度可能很大，实际分配的空间却很少。硬链接或共享数据块也会影响删除文件后能释放的空间。

例如，`demo` 中只有一个空文件和一个内容为 `abc` 的文件，后者没有换行和 BOM。第一条显示 `3 B`，榜单中两个文件分别占 `3 B` 和 `0 B`。

## 目录中有链接时

目录链接默认只统计链接本身，即使路径以分隔符结尾。需要统计目标目录时，显式使用 `--follow`。

Unix 下，若目录参数包含 `link/../data`，榜单会保留链接后的 `..`。再次打开文件时请沿用输出路径，提前消去 `link/..` 可能会指向别的文件。

## 扫描很慢或结果不完整时

多个子目录可以用 `sizex --jobs 4 demo` 并行读取。默认串行。最多同时读取 64 个目录，指定更大的正整数也不会增加并发量。配合 `--follow` 和正数 `--max-visited` 时，程序按文件名顺序逐层深入，先访问哪些目录不受任务完成顺序影响。

扫描时增删文件可能改变结果。若子目录中途读取失败，目录本身仍计数，里面读到的部分文件不计入总量和榜单。遇到退出码 1 时，查看 JSON 中的 `paths[].errors`，确认哪些路径没有统计完整。

## 从清单读取路径

只给一个 `-` 时，sizex 会先读完整份清单，按输入顺序检查所有顶层路径，再分块统计。在 Bash 或 Zsh 中可以把多个路径按行交给它。

```sh
printf '%s\n' demo . | sizex --json -
```

行清单接受 LF、CRLF 和无换行的末条，跳过空白行。路径本身含换行时可用 `find demo -type f -print0 | sizex --read0 --json -`。每条路径最多 1 MiB，不含终止符或行模式的首行 BOM。路径还需符合系统限制。

`--read0` 保留路径里的空白。零字节输入成功，`result.paths` 是空数组。一个 NUL 代表空记录，整批失败并返回 3。**末项即使没有 NUL 也会参与统计。** 如果 `a.csv.bak` 被截成 `a.csv`，恰好后者也存在，统计会成功。处理外部清单前先核对[上游状态和原始字节](../../development/path-pipes.md)。

Windows 上，逐行和 NUL 清单都要求有效的 UTF-8。遇到坏编码时，sizex 会指出记录序号，在统计前整批返回 3，JSON 的 `result` 为 `null`。文件名本来就含 `�`（U+FFFD）时可以正常统计。请让上游直接写出 UTF-8，避免在传入前就把坏字节替换成另一个文件的名字。

Unix 上，`--read0` 按原始字节读取路径，文本结果保留这些字节。[JSON 输出](../../schemas/sizex-output.schema.json)会把无效字节替换为 U+FFFD。例如在 Linux 上，[两个不同的文件](recentx.md#给脚本传递路径)可以分别统计为 2 和 4 字节，路径却都显示为 `src/x�.txt`。要再读取其中一个，请保留输入清单，在未用 `--sort` 时按输入顺序对应结果，避免用 JSON 路径重新打开文件。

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

要区分空目录和零字节文件，可用 [emptyx](emptyx.md) 进一步筛选。
