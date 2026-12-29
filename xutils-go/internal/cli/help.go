package cli

const helpHeader = `sizex — 查看目录大小，在同次扫描中找出最大的普通文件。

用法：
  sizex [选项] [路径...]

  省略路径时统计当前目录 "."；可给定多个文件或目录，逐个汇总。
  只读；stdout 输出结果，stderr 输出警告和进度。

`

const helpExamples = `常用任务示例：
  查看目录大小：
    sizex .
    sizex --max-depth 1 --sort .

  找最大文件（默认按逻辑大小降序）：
    sizex --top-files 10 .

  需要时调整统计方式：
    sizex --allocated --bytes .                         # 查看实际占用的精确字节
    sizex --exclude build .                            # 不计入 build 目录
    sizex --top-files 5 --top-by allocated --json .      # 按占用排名，交给脚本

  生成补全脚本（只输出脚本，不修改配置）：
    sizex --completion bash

`

const helpFooter = `统计口径与详细参考：
  默认是逻辑大小；实际占用受稀疏、压缩和文件系统影响，可能不同。
  --max-depth 只限制目录小计展示，找最大文件仍扫描完整子树。
  --sort 按逻辑大小排目录；--allocated 只改汇总显示，不改文件榜排序指标。
  硬链接默认各自计数；--dedupe-hardlinks 只去重体积，不减少文件数。
  单独 "-" 从 stdin 逐行读路径，空行跳过；不能与位置路径混用。
  --read0 仅与单独 "-" 同用，读取 NUL 记录；记录内换行和空格原样保留。
  零字节表示没有路径，空项返回 3。末项缺 NUL 仍会统计，请先确认上游成功且清单完整。
  Windows 的逐行和 NUL 清单都要求 UTF-8，编码无效时整批返回 3。Unix 保留路径原字节。
  每条路径最多 1 MiB，不含记录终止符或首行 BOM。参数无效时不等待清单。
  读完清单并预检全部路径后按输入顺序统计。大清单及结果需要临时磁盘。
  建议使用 UTF-8。Unix 人类轨保留路径字节，JSON 用 U+FFFD 替换无效 UTF-8。
  默认不跟随目录链接，包括带尾分隔符的顶层链接。
  完整大小语义、JSON 字段、硬链接与文件系统限制见 docs/tools/sizex.md。

退出码：
  0 成功 · 1 一般性/部分失败（含 I/O 错误或深层跳过）· 2 用法错误 · 3 输入无效
  4 顶层路径不存在 · 5 顶层路径无权限

`
