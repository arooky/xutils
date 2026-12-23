# envx · 检查变量状态与查询环境变量

只查看需要的变量，避免把整个环境写进日志。示例使用当前进程的 PATH。

```sh
envx PATH
```

`exists` 表明变量是否存在，`value` 显示当前进程实际继承的搜索路径。

## 检查一组变量，不显示原值

```sh
envx --check PATH ENVX_DEMO
envx --check --non-empty --file .env FOO EMPTY
```

第一条检查两个名字是否存在。第二条检查当前目录里的 `.env`，可先写入两行 `FOO=demo` 和 `EMPTY=`。这时 FOO 为 `non_empty`（非空），EMPTY 为 `empty`（空值），整条命令返回 1。去掉 `--non-empty` 就会通过。只有空格的值也算非空。找不到的名字显示为 `missing`。

全部满足时返回 0，有任一不满足时返回 1。每个名字都按输入顺序报告，重复项照列。加 `-q` 只列未通过的名字，加 `--json` 可逐项读取 `result.checks` 的 `name`、`state` 和 `passed`。检查不输出变量值或长度，分享日志前仍请确认名称和文件路径可公开。

检查也能用 `--file -` 从管道读取配置，或用 `--target` 选择环境。Windows 环境忽略大小写，Linux 环境区分大小写。配置文本始终区分大小写，同名键以最后一条为准。不要和 `--split` 同用。

## 按文件或管道里的名字检查

在 `names.txt` 里每行写一个变量名，例如第一行 `PATH`，第二行 `ENVX_DEMO`。只写名字，不写等号和值。

```sh
envx --check --names-from names.txt
envx --check --non-empty --names-from - --json
```

第一条列出各项状态，末尾汇总总数、缺失、空值和通过数。第二条从标准输入读同样的清单，要求每项非空，计数见 `result.summary`。重复名称按出现次数统计。`-q` 只列未通过的名字。

清单只查当前进程，与 `--file` 读取的配置分开使用。请使用 UTF-8、每行一个名字，不要留空行。最多 1 MiB 和 65,536 项。格式错误时不会输出部分结果。

## 逐项查看搜索目录

```sh
envx --split PATH
```

按条目核对安装目录和顺序，留意旧版本的目录是否排在前面。

## 使用提示

无参数的 `envx -q` 只列变量名。加上变量名后，`envx -q PATH` 会直接打印值。`--json` 也会包含原值，不能靠 `-q` 隐去。分享日志前请核对实际使用的命令。

刚改过环境配置时，请确认调用程序是否继承了新环境。找具体命令可用 [whichx](whichx.md)。

[完整参数、结果与退出码](../../tools/envx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
