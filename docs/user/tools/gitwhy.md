# gitwhy · 查一行代码上次由谁修改

在已有提交的仓库根目录执行，确保 `README.md` 已被跟踪且首行有内容。

```sh
gitwhy README.md
```

查看整个文件最近的变更归属。

## 追溯首行

```sh
gitwhy --revision HEAD --line 1 README.md
```

定位 HEAD 中第一行最后一次修改对应的提交和作者。

## 查同次提交还改了哪些文件

```sh
gitwhy --line 1 README.md --show-files
gitwhy --revision HEAD README.md --show-files --json
```

第一条列出首行所属提交修改的路径。第二条查 HEAD 快照中文件的最近一次修改，读取 JSON 的 `result.files`。两次查到的提交可能不同，也可能都比 HEAD 更早。工作区新增且未提交的行没有归属，可用 `--revision HEAD` 查询已提交的版本。

清单相对仓库根，包含已删路径。改名列出新旧名称，合并提交与第一父提交比较，根提交与空树比较。最多 10000 条记录，超限返回 3，不输出部分结果。查询多条历史或多行归属时，请先去掉 `--show-files`。

## 使用提示

把 README.md 换成仓库中已提交的文件。指定行号前，先确认目标版本包含该行。

文件最后一次改动可能没有涉及首行。了解前后几次演变可用 [gitrecent](gitrecent.md)。

[完整参数、结果与退出码](../../tools/gitwhy.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
