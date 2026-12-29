# 用 envx 检查程序能读到哪些环境变量

改过 PATH 后，已经打开的终端可能还保留旧值。先在出现问题的终端中检查变量状态。

```sh
envx --check PATH
```

看到 `non_empty` 和 `PATH`，说明变量已设置且非空。这个检查不会显示路径内容。要看进程实际继承了哪些目录，再用 `envx PATH` 读取 `value`。分享结果前请移除个人目录和敏感数据。

如果想知道运行 `git` 时会找到哪个程序，直接用 [whichx](whichx.md)。

## 列出名称，需要时再看值

```sh
envx
envx --file .env --json
```

第一条逐行列出当前进程的变量名。第二条只看当前目录的 `.env`，可先写入 `FOO=demo` 和 `EMPTY=` 两行。JSON 的 `result.variables` 每项只有 `name`。从 `--file -` 读配置或用 `--target` 选环境也一样。`-v` 不会让列表显示值。

只需要某个值时，用 `envx --file .env FOO`。从旧版本迁移时，如果脚本确实要读取全部值，在受控环境中改用 `envx --file .env --reveal` 或 `envx --file .env --json --reveal`。前者输出 `EMPTY=` 和 `FOO=demo`，后者每项增加 `value`，其中 `EMPTY` 的值是空字符串。请勿将全量输出贴到工单里。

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

`--reveal` 只用于列表，不能同时传入名称、检查或拆分选项。列出时，`-q` 让文本始终只显示名称，JSON 仍按 `--reveal` 决定是否包含值。查单名时，`envx -q PATH` 会直接打印值。分享日志前还要核对名称和文件路径。
