# whichx · 找出为什么运行的仍是旧版本

在出现问题的终端里查询命令名。下面用 `whichx` 自己举例，可以把最后一个参数换成 `git`。

```sh
whichx whichx
whichx -a whichx
```

第一条给出按 PATH 选中的程序。第二条按查找顺序列出所有候选。如果两份安装都在，先核对排在前面的那一份。

1. 加上 `--why` 查看选择依据。
2. 核实新程序的来源后，用它的绝对路径运行 `--version`。
3. 版本正确后再调整 PATH。打开新终端，重新查询。PowerShell 用户还可以用 `Get-Command whichx -All` 检查别名和函数。

需要核对当前进程实际继承的路径时，见 [envx](envx.md)。

## 排查相对搜索目录

用 `whichx path` 查看原始条目，用 `whichx resolve --why whichx` 核对第几项命中。Unix 上若 `link` 指向 `real/child`，`link/..` 会查找 `real`。若中间目录不存在、是普通文件或无法进入，Whichx 跳过该项，继续查找。

使用 `--env` 读取旧快照时，相对目录仍从本次运行的工作目录开始查找。结果还取决于当前机器上的文件和权限。Windows 的变量占位符也取自当前环境。

## 使用提示

`--env` 可读取普通文件或指向它的符号链接。快照连同 BOM 最多 8 MiB。超限时退出 3，JSON 中的错误码是 `invalid_env_file`。可只导出 `path` 和可选的 `pathext` 再试。

命令名与子命令重名时，在名称前加 `--`。查不到 git 时，检查它的安装目录是否在当前 PATH 中。

Unix 上仅列当前调用身份可执行的普通文件，权限位本身不足以确认命中。文件版本探测不会执行候选。

[完整参数、结果与退出码](../../tools/whichx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
