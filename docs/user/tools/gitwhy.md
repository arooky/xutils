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

## 使用提示

把 README.md 换成仓库中已提交的文件。指定行号前，先确认目标版本包含该行。

文件最后一次改动可能没有涉及首行。了解前后几次演变可用 [gitrecent](gitrecent.md)。

[完整参数、结果与退出码](../../tools/gitwhy.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
