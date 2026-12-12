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

每条路径使用 UTF-8，末尾一个 NUL。生产者与消费者之间不要拆行、修剪空白、剥离 BOM 或重新解释选项。文件名可能含空格、中文，Linux 上还可能含回车、换行和反斜杠。

| 消费者 | 参数 | 零字节 | 连续 NUL | 末项缺 NUL |
| --- | --- | --- | --- | --- |
| Linex、Encx、Headx | `--files0-from -` | 成功，零文件 | 3，invalid_path | 3，invalid_path |
| Sizex | `--read0 --json -` | 成功，零项 | 3，invalid_input | 按最后一项处理 |

严格格式错误时整批 `result=null`。内容合法、目标缺失时按各工具原有约定报告。读取器处理顺序、去重和部分失败策略彼此独立。Encx 清单入口限默认检查、`inspect` 和 `find`，不开放 `convert` 或 `newline`。旧管道里的 Hashx 对零字节清单按无输入拒绝，Pathx 可跳过失败项并继续输出。不能靠末端成功判定整条管道成功。

Bash 直接用管道，运行后立刻用 `status=("${PIPESTATUS[@]}")` 保存各段退出码。需要整条管道失败时可启用 `set -o pipefail`。命令替换不能用来保存 NUL 清单。

PowerShell 7.4+ 支持将**原生程序的 stdout 直接送给另一个原生程序的 stdin**，以及用 `>` 将原生 stdout 重定向到文件并保留字节。这里不合并 stderr，不把数据先赋给 PowerShell 变量，也不经过 `ForEach-Object`、`Tee-Object`、`Out-File` 等对象或文本处理。不要把这个约定外推到 Windows PowerShell 5.1 或 PowerShell 7.3 及更早版本。在这些环境中可改用 Bash 或 Python 的二进制子进程管道。

## 先检查上游再使用结果

直连仅用于只读查看。上游可能已经写出若干完整记录，随后才返回失败。即使严格检查每条记录，也无法由末尾 NUL 发现这类失败。PowerShell 原生管道末尾的 `$LASTEXITCODE` 只代表末端命令。要阻止失败清单被使用，可先在私有目录保存字节，确认上游成功再启动消费者。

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

## 本地回归

```sh
python -B scripts/tests/path-pipes.py --bin ./bin
```

提供九款可信的本机程序及其运行依赖，即 Gitrecent、Recentx、Emptyx、Pathx、Hashx、Sizex、Linex、Encx 和 Headx。需要 Git、Bash 和 PowerShell 7.4+。Windows 默认按 Git 安装位置寻找 Git Bash。可用 `--bash`、`--pwsh` 指定程序绝对路径。

脚本保留原有内核管道逐段检查，在隔离的临时 Git 仓库加入真实 Bash 和 PowerShell 管道。每种 shell 都检查两种生产者、字面路径、空流、截断、空项与四个下游的 24 种组合。Bash 检查各段退出码。PowerShell 单独检查相同生产者的状态和原始输出，再核对直连的末端状态与内容。两者还测试错误参数和主动输出有效前缀后退出 23 的生产者，确认先暂存再检查的流程不会在失败时运行下游。结束时核对工作树内业务文件的名称与内容。测试不访问远端，不修改持久的 Git 配置。
