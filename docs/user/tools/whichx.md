# 用 whichx 排查命令版本不符

升级后仍在使用旧版，先在出现问题的终端中查路径。以下以 `git` 为例，换成要查的名称即可。整个过程无需运行候选程序。

```sh
whichx git
whichx -a --why git
```

第一条给出 PATH 首选路径。第二条的 `Selected` 显示同一路径，`Candidates` 列出所有候选。单用 `whichx -a git` 可以只看路径。

- **旧目录排在前面**　假设旧安装在 PATH 第 2 项，新安装在第 5 项。首选行的 `PATH[02]` 给出目录序号，新安装的 `shadowed by 1 (later PATH directory)` 表示它排在候选 1 后面。这里的 `1` 是候选序号。Windows 同一目录内还要看 `PATHEXT` 扩展名顺序。
- **首选路径正确，却像是旧版**　用 `whichx -a --why --trace git` 查看符号链接、shim 或脚本的转发线索。若 `trace: script -> ...` 仍指向旧目录，检查该脚本。没有箭头也可能是脚本写法无法识别。`--probe-version` 只尝试读取文件版本，不能证明最终启动的版本。

## 核对当前 Shell 实际选了什么

在原终端检查同名函数、别名和内建命令。即使 `whichx` 退出 1，当前 Shell 也可能认识这个名称。

PowerShell 查看首项的 `CommandType`。若是 `Function` 或 `Alias`，先查它的来源。后面的 `Application` 才对应磁盘上的程序。

```powershell
Get-Command -Name git -All | Select-Object CommandType, Name, Path
```

Bash 第一条查询命令类型，第二条列出 PATH 中的程序。若显示 `function`，只调整 PATH 无法改变函数优先的情况。还可用 `hash -t git` 查看有无缓存路径。

```bash
type -t -- git
type -a -p -- git
```

若确实是目录顺序问题，确认安装来源后再调整 PATH，并在新终端复查。核对当前进程继承的路径可用 [envx](envx.md)。

## 排查相对搜索目录

用 `whichx path` 查看原始条目，用 `whichx resolve --why whichx` 核对第几项命中。Unix 上若 `link` 指向 `real/child`，`link/..` 会查找 `real`。若中间目录不存在、是普通文件或无法进入，Whichx 跳过该项，继续查找。

使用 `--env` 读取旧快照时，相对目录仍从本次运行的工作目录开始查找。结果还取决于当前机器上的文件和权限。Windows 的变量占位符也取自当前环境。

运行 `whichx --env lookup.json git` 前，把 PATH 原始字符串写入 JSON 对象的 `path` 字段。例如 Linux 用 `{"path":"/opt/bin:/usr/bin"}`，Windows 可用两个相对目录 `{"path":"bin;tools","pathext":".EXE;.CMD"}`。后者会先查当前工作目录下的 `bin`，再查 `tools`。`pathext` 可省略。请替换为实际环境的原文，妥善保存个人路径。

顶层的 `path` 和 `pathext` 各自只能写一次。字段名忽略大小写，JSON 转义也会先解码。例如 `{"PATH":"bin","p\u0061th":"tools"}` 写了两次 `path`。Whichx 会退出 3，返回 `invalid_env_file`，不选择程序。请把要查的目录按优先顺序写入同一条 PATH 字符串。

`driftx snapshot` 里的 `path` 是目录数组，直接传给 `--env` 会返回 3。要追溯过去的选择，请在当时保存 `whichx --json -a git` 的结果，再按 [runx 的离线对照](runx.md#用离线报告解释差异) 区分路径顺序、查找结果和实际运行。

## 使用提示

`--env` 可读取普通文件或指向它的符号链接。快照连同 BOM 最多 8 MiB。超限时退出 3，JSON 中的错误码是 `invalid_env_file`。可只导出 `path` 和可选的 `pathext` 再试。

命令名与子命令重名时，在名称前加 `--`。查不到 git 时，检查它的安装目录是否在当前 PATH 中。

Unix 上仅列当前调用身份可执行的普通文件，权限位本身不足以确认命中。文件版本探测不会执行候选。
