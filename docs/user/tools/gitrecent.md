# gitrecent · 回顾仓库最近的改动

在已有提交且跟踪了 `README.md` 的 Git 仓库根目录执行。

```sh
gitrecent --limit 5
```

查看最近五条提交。仓库不足五条时列出已有记录。

## 提交前分别看哪些文件变了

在工作树里一次选一个范围，第一次提交前也可以用。

```sh
gitrecent --staged
gitrecent --unstaged --json
gitrecent --untracked --files-only --existing -0
```

第一条比较 HEAD 和暂存区，第二条比较索引和工作树，第三条只列未跟踪且没有被忽略的普通文件。同一个文件暂存后又修改，会同时出现在前两次查询中。明细 JSON 的 `result.source` 分别为 `staged`、`unstaged`、`untracked`，每项变化的 `status` 见下文。未跟踪文件用 `?` 表示。

在 Bash 中把已暂存的文件名交给 [encx](encx.md) 检查编码，或把未暂存的源文件交给 [linex](linex.md) 统计行数。下游和 gitrecent 需在同一目录运行。

```bash
(set -o pipefail; gitrecent --staged --renames --status AMR --files-only --existing -0 | encx --files0-from -)
(set -o pipefail; gitrecent --unstaged --extensions cs --files-only --existing -0 | linex --files0-from -)
```

**清单只传路径。** 即使路径已暂存，下游也读取工作树当前字节。若暂存后又写了一行，linex 会算上这一行。需要确认即将提交的内容时，直接用 `git diff --cached` 查看补丁。

三个范围均支持 `--extensions` 和仓库根相对的路径限定，例如 `gitrecent --staged --extensions cs -- src/`。不要与 `--net`、`--range` 或提交筛选和统计选项混用。已跟踪的两种查询支持 `--status` 和 `--renames`，未跟踪查询不接受这两个选项。只在磁盘移动一个文件时，原路径可能显示为未暂存删除，新路径要另查未跟踪文件。已跟踪查询遇到范围内的合并冲突会退出 1，请先解决冲突或缩小路径范围。

## 只看说明文件的改动

```sh
gitrecent -- README.md
```

分隔符后的名称作为路径筛选。

## 把历史触及的文件交给其他工具

在 Bash 中逐条运行。后两条分别需要安装 [sizex](sizex.md) 和 [hashx](hashx.md)。括号内的 `pipefail` 仅对当前示例生效，上游失败时整条管道也会返回非零值。

```bash
gitrecent --files-only
(set -o pipefail; gitrecent --files-only --existing -0 | sizex --read0 -)
(set -o pipefail; gitrecent --files-only --existing -0 | hashx hash --files0-from -)
```

第一条 gitrecent 命令按触及次数从多到少列出路径，同名只列一次。路径相对调用时的当前目录，跨盘时是绝对路径。可加 `--range base..topic`（换为已有引用）或 `--extensions cs,md` 缩小范围。路径带换行时须用 `-0` 或 `--zero`，以 NUL 结束每条记录。文件名恰好是 `-` 时用 `./-` 避免下游误读。空清单不写任何字节，hashx 会把空输入判为无效（退出 3）。

默认保留已删路径，改名按 Git 日志列名，旧名也可能出现。对同一文件先修改再还原也会列出。`--existing` 只保留工作树中现为普通文件的历史路径，跳过目录、链接和特殊文件。它会包含同名重建的文件，未触及的未跟踪文件不会出现。下游读取当前内容。检查文件类型时权限不足会退出 5，查询后文件仍可能变化。使用管道时也要检查上游退出状态。

## 只列两个版本之间仍有差异的文件

把 `base`、`topic` 换成本地仓库已有的两个提交或分支。

```sh
gitrecent --files-only --net --range base..topic
gitrecent --files-only --net --range base..topic --extensions cs,md --existing -0 -- src/
```

净变化直接比较两棵树，按原路径升序列出。已还原的改动不出现，改名列旧名与新名，删除保留旧名。第二条只保留当前工作树中的普通文件，用 NUL 分隔，适合交给支持该格式的下游。若要按作者、日期、第一父提交或提交数量筛选，请使用历史清单，去掉 `--net`。

## 区分新增、修改、删除、改名和类型变化

先看所有变化，再筛出新增、修改和改名。若要将改名后的文件交给另一个程序，第三条只写新路径，每条以 NUL 结束。

```sh
gitrecent --net --range base..topic
gitrecent --net --range base..topic --renames --status AMR --json
gitrecent --net --range base..topic --renames --status R --files-only -0
```

`--status` 可以组合 A（新增）、M（内容或可执行位修改）、D（删除）、R（改名）、T（类型变化，如文件变为符号链接）。使用大写字母，不加逗号，不要重复。R 须搭配 `--renames`。省略状态筛选会列出所有变化。空结果退出 0。

默认将改名拆成删除和新增。`--renames` 让 Git 按 50% 相似度门槛判断改名，明细显示旧名、新名和分数。JSON 的 `result.changes` 每项都有 `status` 和 `path`，只有 R 才有非空的 `old_path` 和 `similarity`。路径相对仓库根，删除用原名，改名用新名。`--extensions` 按这个路径筛选。Git 先处理 `--` 后的路径限定，若只命中改名的一端，可能只看到新增或删除。想看跨目录改名时，请先去掉路径限定。大量候选也可能使 Git 跳过部分相似度计算。

## 使用提示

当前目录不在仓库内时，可把仓库路径作为第一个参数。仅按文件筛选时，记得在路径前加 --。

工作区里尚未提交的修改不会成为历史提交。要查某一行上次由谁修改，用 [gitwhy](gitwhy.md)。

[完整参数、结果与退出码](../../tools/gitrecent.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
