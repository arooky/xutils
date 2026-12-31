# 路径清单的跨工具管道

## 从变更中选文件

在同一个工作目录运行两端。假设当前仓库的 HEAD 至少有两代祖先，以下命令适用于 Bash 和 PowerShell 7.4 及以上的原生程序直连。

```sh
gitrecent --files-only --net --range HEAD~2..HEAD --existing -0 | linex --files0-from - --json
gitrecent --files-only --net --range HEAD~2..HEAD --existing -0 | encx --files0-from - --json
gitrecent --files-only --net --range HEAD~2..HEAD --existing -0 | headx --files0-from - --json
recentx --zero src | sizex --read0 --json -
```

`--net` 比较两端的净差异。中途修改又完全还原的路径被排除。去掉 `--net` 则按提交触及历史列出路径。`--existing` 只保留当前存在的普通文件，下游读取的是当前工作树。Gitrecent 输出相对调用目录的路径，在仓库根将名为连字符的文件写为 `./-`。这与清单中的字面 `-` 都可用于上面四款读取器。

## 字节和错误边界

六种读取方式都能处理 UTF-8 路径，每条末尾一个 NUL。生产者与消费者之间不要拆行、修剪空白、剥离 BOM 或重新解释选项。文件名可能含空格、中文，Linux 上还可能含回车、换行和反斜杠。Linux 文件名若含非法 UTF-8 字节，上游仍可能原样写出，不要用替换字符生成另一个文件名。

从 Linux 传到 Windows 时，请在转换路径或解码成文本前验证 UTF-8。Sizex 在 Windows 上遇到无效编码会整批返回 3，在 Unix 上则按原始字节统计。假如一个目录里同时有 `x�.txt` 和字节序列 `x\xff.txt`，Unix 的统计结果可能显示出两个相同的 JSON 路径。要保留文件身份，请留存原始清单，避免用显示名重新打开文件。

先区分三种输入。零字节流表示没有记录，单个 `\0` 表示一条空记录，`one\0\0last\0` 则在两条路径之间夹了一条空记录。下表的数字是退出码。假定所有非空项都能正常处理。

| 读取命令 | 零字节流 | 空项（单个或连续 NUL） | 末项非空但缺 NUL |
| --- | --- | --- | --- |
| `pathx normalize --read0 -0 -` | 0，无输出 | 3，跳过空项，仍输出其余路径 | 0，输出时补上 NUL |
| `sizex --read0 --json -` | 0，零项 | 3，`invalid_input` | 0，按最后一项处理 |
| `hashx hash --files0-from - --json` | 3，`invalid_input` | 3，`invalid_input` | 3，`invalid_input` |
| `linex --files0-from - --json` | 0，零文件 | 3，`invalid_path` | 3，`invalid_path` |
| `encx --files0-from - --json` | 0，零文件 | 3，`invalid_path` | 3，`invalid_path` |
| `headx --files0-from - --json` | 0，零文件 | 3，`invalid_path` | 3，`invalid_path` |

表中 JSON 命令遇到这些格式错误时整批 `result=null`。内容合法、目标缺失时按各工具原有约定报告。读取器处理顺序、去重和部分失败策略彼此独立。Encx 清单入口限默认检查、`inspect` 和 `find`，不开放 `convert` 或 `newline`。

- `recentx -0 .` 或 `emptyx --kind file -0 .` 扫描成功且无命中时输出零字节。需要生成摘要时，先确认上游成功，业务允许无命中才跳过 Hashx。零字节文件本身可以正常计算摘要。
- **在规范化之前检查原始清单。** 假设 `one.bak\0` 截断为 `one`，目录中恰好也有 `one`。Sizex 会统计另一个文件。Hashx 直接读会拒绝，但 Pathx 用 `-0` 输出 `one\0` 后，Hashx 已无法发现截断。Pathx 也会对空项报错后继续输出，必须检查它的退出码。

Bash 直接用管道，运行后立刻用 `status=("${PIPESTATUS[@]}")` 保存各段退出码。需要整条管道失败时可启用 `set -o pipefail`。命令替换不能用来保存 NUL 清单。

PowerShell 7.4+ 支持将**原生程序的 stdout 直接送给另一个原生程序的 stdin**，以及用 `>` 将原生 stdout 重定向到文件并保留字节。这里不合并 stderr，不把数据先赋给 PowerShell 变量，也不经过 `ForEach-Object`、`Tee-Object`、`Out-File` 等对象或文本处理。不要把这个约定外推到 Windows PowerShell 5.1 或 PowerShell 7.3 及更早版本。在这些环境中可改用 Bash 或 Python 的二进制子进程管道。

## 先检查上游再使用结果

直连仅用于只读查看。上游可能已经写出若干完整记录，随后才返回失败。即使严格检查每条记录，也无法由末尾 NUL 发现这类失败。PowerShell 原生管道末尾的 `$LASTEXITCODE` 只代表末端命令。要阻止失败清单被使用，可先在私有目录保存字节，确认上游成功再启动消费者。

例如扫描目录时仅能读取一部分文件，Recentx 或 Emptyx 可能返回 1。此时 Pathx 和 Hashx 对收到的有效路径都能返回 0，生成的摘要只覆盖部分文件。以下示例在上游成功后才把原始清单交给严格读取器。

```bash
(
  work=$(mktemp -d) || exit 1
  trap 'rm -f -- "$work/paths.bin"; rmdir -- "$work"' EXIT
  gitrecent --files-only --net --range HEAD~2..HEAD --existing -0 > "$work/paths.bin" || exit "$?"
  linex --files0-from "$work/paths.bin" --json
)
```

```powershell
#requires -Version 7.4
$work = [IO.Directory]::CreateTempSubdirectory()
$list = Join-Path $work.FullName 'paths.bin'
try {
    gitrecent --files-only --net --range HEAD~2..HEAD --existing -0 > $list
    if ($LASTEXITCODE -ne 0) { throw "生成清单失败，退出码 $LASTEXITCODE" }
    linex --files0-from $list --json
    if ($LASTEXITCODE -ne 0) { throw "读取清单失败，退出码 $LASTEXITCODE" }
} finally {
    [IO.File]::Delete($list)
    $work.Delete()
}
```

若要用 Sizex 统计且要求完整记录，可以像下面这样在 Python 中先检查原始字节。这个例子把清单读入内存，适合规模较小的清单。零字节输入会得到零项结果。

```python
import subprocess

raw = subprocess.run(["recentx", "--zero", "src"], stdout=subprocess.PIPE, check=True).stdout
if raw and (not raw.endswith(b"\0") or raw.startswith(b"\0") or b"\0\0" in raw):
    raise SystemExit("路径清单有空项或缺少末尾 NUL")
raw.decode("utf-8")  # 检查编码，仍把原始字节交给下游
subprocess.run(["sizex", "--read0", "--json", "-"], input=raw, check=True)
```

## 在 Windows 和 WSL 之间传递清单

要在另一端核对最新报告的摘要，先确认两边看到的是同一个目录。下面假设 Windows 的 `C:\work\reports` 在 WSL 的 Ubuntu 中挂载为 `/mnt/c/work/reports`。目录中只放练习文件，名称在两边都有效。Windows 程序在 `C:\xutils\bin`，Linux 程序在 `/usr/local/bin`。按实际情况替换为可信的程序和目录。

示例需要 WSL 互操作。从 WSL 调用 Windows 程序时，先用 `test -x /mnt/c/xutils/bin/recentx.exe` 确认挂载盘上的程序可执行。若无法启动对端程序，应在生产端单独生成清单，确认退出成功后，再把原始二进制文件交给读取端。

在**读取文件的一端**，从仓库根目录用 Python 3.12 或更高版本运行。示例直接启动对端的 Recentx，把退出状态和原始字节一起交给[清单检查函数](../../scripts/examples/path_list.py)。清单和输出均暂存在内存中，适合小批量核对。

```python
import os
import subprocess
import sys

from scripts.examples.path_list import consume_paths

if os.name == "nt":  # WSL 生成，Windows 读取
    producer = [r"C:\Windows\System32\wsl.exe", "-d", "Ubuntu", "--exec",
                "/usr/local/bin/recentx", "--top", "1", "-0", "/mnt/c/work/reports"]
    pathx, hashx, target = r"C:\xutils\bin\pathx.exe", r"C:\xutils\bin\hashx.exe", "windows"
else:  # Windows 生成，WSL 读取
    producer = ["/mnt/c/xutils/bin/recentx.exe", "--top", "1", "-0", r"C:\work\reports"]
    pathx, hashx, target = "/usr/local/bin/pathx", "/usr/local/bin/hashx", "wsl"

source = subprocess.run(producer, stdout=subprocess.PIPE, timeout=30)
report = consume_paths(source, pathx, target, [hashx, "hash", "--files0-from", "-", "--json"])
if report is None:
    print("没有命中，已跳过核对")
else:
    sys.stdout.buffer.write(report)
```

1. 先检查生产者退出码。即使收到一条完整路径，生产者失败也要丢弃输出。成功且零字节时，示例允许零目标并跳过转换和摘要。必须找到报告的任务应在收到 `None` 时判为失败。
2. 对非空清单，先拒绝非法 UTF-8、空项和未以 NUL 结束的末项。假如 `样本 abc.txt.bak` 的末尾丢失了 `.bak` 和 NUL，先转换会补上 NUL，两端都有可能成功读到同目录的 `样本 abc.txt`。
3. 检查通过才用 `pathx convert --to windows --read0 -0 -` 或 `pathx convert --to wsl --read0 -0 -` 转换。转换成功、输出格式有效且记录数不变，才启动 Hashx。否则丢弃已写出的路径。

格式或条数不对时抛出 `ValueError`，任一进程返回非零时抛出 `subprocess.CalledProcessError`。三个进程分别限时 30 秒，超时抛出 `subprocess.TimeoutExpired`。

转换前就已丢失的整条记录无法靠分隔符或前后计数发现。检查函数也不会判断[两个不同的输入是否转成同一路径](../user/tools/pathx.md#在-windows-和-wsl-之间转换路径)。Pathx 按路径写法转换，不查询实际挂载表，也无法证明文件在扫描后没有被替换。需要核对文件数量和内容时，另与可信的预期清单和摘要比较。

## 本地回归

只检查文件名能否复用时，准备 Recentx、Emptyx、Sizex、Encx 和 Pathx，运行 `python -B scripts/tests/path-reuse.py --bin ./bin`。两端都测试合法 U+FFFD 和转换后的同名路径。Linux 另建含单字节 FF 的文件，逐项对照 NUL 清单、JSON 名称和文件大小。Windows 检查 Sizex 拒绝含坏编码的清单。

完整管道回归另行运行。

```sh
python -B scripts/tests/path-pipes.py --bin ./bin
```

提供九款可信的本机程序及其运行依赖，即 Gitrecent、Recentx、Emptyx、Pathx、Hashx、Sizex、Linex、Encx 和 Headx。需要 Git、Bash 和 PowerShell 7.4+。Windows 默认按 Git 安装位置寻找 Git Bash。可用 `--bash`、`--pwsh` 指定程序绝对路径。

脚本将零字节、单个 NUL、两条路径间的空项、截断、合法特殊文件名分别直送六种读取器，检查退出码、错误和实际输出。内核管道逐段检查生产者、规范化和摘要结果。非 root 的 Linux 测试还用不可读子目录制造真实的部分扫描失败。

跨系统用例分两步，不要求安装 WSL。先比对 Windows 和 WSL 绝对路径双向转换的原始字节，不访问示例盘符。再在本机临时目录中，用另一平台的分隔符传入相对路径。截去 `.bak` 和末尾 NUL 后，直接转换会让 Hashx 和 Sizex 从 9 字节的目标改读另一个 2 字节文件。测试核对上面的检查函数能在转换前拦截截断，并在转换部分失败或丢项时阻止后续读取。

在隔离的临时 Git 仓库中，Bash 和 PowerShell 各检查两种真实生产者、字面路径、空流、截断、空项、部分输出后失败与四个下游的 28 种组合。Bash 检查各段退出码。PowerShell 单独检查相同生产者的状态和原始输出，再核对直连的末端状态与内容。两者还测试错误参数和输出有效前缀后退出 23 的生产者，确认先暂存再检查的流程不会在失败时运行下游。结束时核对工作树内业务文件的名称与内容。测试不访问远端，不修改持久的 Git 配置。
