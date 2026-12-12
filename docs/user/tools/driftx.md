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

## 只记录变量是否设置

在私有空目录中运行以下命令。已有的 `states.json` 会被替换。第一条保存常用变量的状态，第二条对照当前终端。

```sh
driftx snapshot --scope env --env-state-only states.json
driftx check --scope env states.json
```

快照只为每个变量记录名称和三种状态之一。未设置为 `unset`，空字符串为 `empty`，非空为 `nonempty`。两个非空值之间的变化不会报告，也不保存值的摘要。若需额外检查自己的变量，可在两条命令中都加 `--vars-file vars.txt`，每行一个变量名，无需填写值。默认的 16 个变量依然会被检查。

`diff` 或 `check` 读到状态快照时自动对双方变量隐藏原值。已有两份旧快照时也可以这样比较，原文件仍含原值，须继续妥善保管。

```sh
driftx diff --scope env --env-state-only before.json after.json
```

退出 0 只表示选中记录的状态和系统、架构一致。变量未记录与查询后未设置有区别，名单不同会返回 1。JSON 中 `env_comparison` 为 `state_only`，`scope_gaps` 标记缺少采集记录的类别。读取状态快照需要 0.9.0 或更新版本。

**可见范围**依然包含主机名和采集时间。若省略 `--scope env`，还会记录 PATH 和工具位置。显式开启版本探测时，工具可能读取环境并在版本首行输出敏感内容。请按需缩小采集范围。

## 使用提示

沿用采集时的范围和清单。旧快照中的空数组无法说明当初是否采集了这一类。开启版本探测会运行找到的程序。默认保留旧的拆分规则。Windows 引号内含分号或 Unix 路径带有效空格时，请在新建快照与核对时都加 `--native-path`，可同时加 `--diagnostics` 查看原因。旧快照中已丢失的字符不能还原。也可以用 [envx](envx.md) 核对。

[完整参数、结果与退出码](../../tools/driftx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
