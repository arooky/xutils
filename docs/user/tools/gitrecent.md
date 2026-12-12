# gitrecent · 回顾仓库最近的改动

在已有提交且跟踪了 `README.md` 的 Git 仓库根目录执行。

```sh
gitrecent --limit 5
```

查看最近五条提交。仓库不足五条时列出已有记录。

## 只看说明文件的改动

```sh
gitrecent -- README.md
```

分隔符后的名称作为路径筛选。

## 使用提示

工作区里尚未提交的修改不会成为历史提交。要查某一行上次由谁修改，用 [gitwhy](gitwhy.md)。

[完整参数、结果与退出码](../../tools/gitrecent.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
