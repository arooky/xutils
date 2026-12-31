# 用 pathx 整理路径或确认文件位置

| 想确认的事 | 用法 |
| --- | --- |
| 路径文字怎样简化 | `pathx normalize`，无需文件存在 |
| 逐层走完路径实际到达哪里 | `pathx resolve`，检查已有路径并跟随链接 |
| 两个名字是否指向同一个文件 | `pathx same --physical`，比较文件身份 |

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

例如下面的 Bash 命令输入三条路径。第一条和第三条分别输出 `a`、`c`，标准错误指出“第 2 条记录：路径为空”，最终返回 3。按 NUL 分隔时，一条路径里的换行不增加记录号。

```bash
printf './a\n\n./c\n' | pathx normalize -
```

**在规范化之前检查原始清单。** 如果最后一项本是 `a.csv.bak`，却只收到 `a.csv` 而没有结尾 NUL，`pathx normalize --read0 -0 -` 仍会输出带 NUL 的 `a.csv`。下游无法判断原来发生过截断。必须整批成功时，先把原始字节保存在扫描目录外，核对[上游退出码和清单格式](../../development/path-pipes.md)，再决定是否需要规范化。

## 在 Windows 和 WSL 之间转换路径

Linux 文件名可以含反斜杠，`convert` 会把它当作分隔符。用 Bash 试一组只涉及路径写法的转换。

```bash
printf '%s\0' 'work/a\b' 'work/a/b' | pathx convert --to windows --read0 -0 - | tr '\0' '\n'
```

输入中的 `a\b` 可以是一个文件名，`a/b` 表示目录 `a` 下的 `b`。输出仍有两条记录，却都是 `work\a\b`。`tr` 只为显示这两条结果把 NUL 换成换行。这个例子没有访问共享盘，无法证明两种名称能在共享盘上共存。

跨系统读写前，先确认两端挂载的是同一目录，名称在两端都有效。按[跨系统交接示例](../../development/path-pipes.md#在-windows-和-wsl-之间传递清单)检查原始清单，因为 `convert` 也会补齐末项的 NUL。即使转换成功且条数相同，遇到不同来源对应同一目标时也要停下来核实。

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

`pathx normalize 资料/说明.txt/..` 也能得到 `资料`，但它没有验证目录是否存在。`is-under` 同样只检查路径写法，不能据此判断文件访问权限。

## 是同一个文件，还是内容恰好一样

准备普通文件 `original.txt`、内容相同的独立副本 `copy.txt` 和指向原文件的硬链接 `alias.txt`。下面最后一条需要另装 [hashx](hashx.md)。

```sh
pathx same original.txt alias.txt
pathx same original.txt alias.txt --physical
pathx same original.txt copy.txt --physical
hashx compare original.txt copy.txt
```

第一条比较路径写法，两个名字不同，返回 1。第二条比较文件身份，硬链接与原名指向同一个文件，返回 0。第三条比较副本，返回 1。第四条核对内容，副本未经修改时返回 0。

用 `pathx <命令> -h` 查看这个操作的参数。`pathx man` 列出完整参考。
