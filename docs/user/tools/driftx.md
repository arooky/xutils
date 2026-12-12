# driftx · 核对 PATH 是否发生变化

在私有空目录中记录当前 PATH，已有同名快照将被替换。快照里可能有个人目录名，保存到私有位置。

```sh
driftx snapshot --scope path paths.json
```

生成一份路径基线。只选择 path 范围时不执行工具版本探测。

## 与当前终端对照

```sh
driftx check --scope path paths.json
```

没有变化时显示 `identical true` 并返回 0，有差异时返回 1。比较不会覆盖原快照。

## 使用提示

沿用采集时的范围和清单。旧快照中的空数组无法说明当初是否采集了这一类。开启版本探测会运行找到的程序。默认保留旧的拆分规则。Windows 引号内含分号或 Unix 路径带有效空格时，请在新建快照与核对时都加 `--native-path`，可同时加 `--diagnostics` 查看原因。旧快照中已丢失的字符不能还原。也可以用 [envx](envx.md) 核对。

[完整参数、结果与退出码](../../tools/driftx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
