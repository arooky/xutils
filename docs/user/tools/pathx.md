# 用 pathx 整理路径或确认文件位置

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

NUL 清单允许文件名包含换行。单独的短横线会写成 `./-`。空项和非法 UTF-8 记录会报错并跳过，后面的合法记录仍可输出。

**在规范化之前检查原始清单。** 如果最后一项本是 `a.csv.bak`，却只收到 `a.csv` 而没有结尾 NUL，`pathx normalize --read0 -0 -` 仍会输出带 NUL 的 `a.csv`。下游无法判断原来发生过截断。必须整批成功时，先把原始字节保存在扫描目录外，核对[上游退出码和清单格式](../../development/path-pipes.md)，再决定是否需要规范化。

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
