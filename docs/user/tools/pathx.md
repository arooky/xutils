# pathx · 整理路径或确认文件位置

生成文件名时，即使目录还没创建，也可以先把多余的路径段消去。

```console
$ pathx normalize 资料/临时/../说明.txt
资料/说明.txt
```

`normalize` 只处理文字。要定位已有文件，特别是路径中有符号链接时，用 [resolve](#确认路径能否实际走通)。要提取文件名或扩展名，用 [split](#查看各部分)。

## 把规范化的文件名交给其他命令

先安装 [hashx](hashx.md)，再在 Linux 的练习目录里用 Bash 执行。目录至少含一个普通文件，名称均为 UTF-8。括号让 `pipefail` 只在这次练习中生效。

~~~bash
(
  set -o pipefail
  find . -type f -print0 | pathx normalize --as unix --read0 -0 - | hashx hash --files0-from - --json
)
~~~

NUL 清单允许文件名包含换行。单独的短横线会写成 `./-`。非法 UTF-8 记录会报错并跳过，后面的合法记录仍可输出。需要整批成功才能继续时，请先把清单写到扫描目录以外的临时文件，再检查退出码和清单长度。

## 查看各部分

```sh
pathx split 资料/说明.txt --json
```

从 JSON 里分别取文件名、扩展名和所在目录，避免自己按点号切分。

## 确认路径能否实际走通

假设 `资料/说明.txt` 是普通文件。下面第一条命令返回 4，错误信息会指出哪个组件不能当作目录。第二条命令先抵消末尾的 `说明.txt/..`，再返回 `资料` 的真实路径。

```sh
pathx resolve 资料/说明.txt/..
pathx resolve 资料/说明.txt/.. -L
```

比较两个文件是否相同可用 `pathx same a b --physical`。它也会检查每一层目录。

用 `pathx <命令> -h` 查看这个操作的参数。`pathx man` 列出完整参考。

[完整参数、结果与退出码](../../tools/pathx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
