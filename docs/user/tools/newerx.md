# newerx · 判断输入是否比产物新

先写 `output.txt`，隔几秒再保存 `input.txt`。

```sh
newerx input.txt output.txt
```

第一个文件更新时显示 `newer first` 并返回 0，适合用在需要重新构建的条件判断中。

## 交换顺序核对时间

```sh
newerx --json output.txt input.txt
```

示例中的产物更早，这次比较返回 1。

## 找出目录树中最新的路径

准备两个已有的目录 `src` 和 `build`，分别运行以下命令。

```sh
newerx src build
newerx --recursive src build
```

第一条只比较两个目录自身。第二条还检查非链接后代，`first_evidence_path` 和 `second_evidence_path` 分别给出两侧最新节点的绝对路径。空目录以自身为准。时间并列时优先选根目录。其余节点按相对路径排序，分隔符统一为 `/`，区分大小写，选择排在最前的一项。

递归扫描仍会遍历整棵树。路径不存在返回 4，无权读取元数据或枚举目录返回 5，这些情况下不会给出部分结果。

## 使用提示

Linux 先进入链接指向的目录再处理 `..`。例如 `jump` 指向 `real/sub` 时，`newerx jump/../input other` 比较 `real/input` 与 `other`。直接指定链接作为比较对象返回 3，末尾加 `/` 也一样。普通文件末尾误加目录分隔符返回 4，删掉分隔符再试。

将 `input.txt` 和 `output.txt` 换成自己的源文件和构建结果。加 `--tolerance 1s` 会将相差不超过一秒的两侧时间视为相同，返回 1。

复制时保留的时间戳可能掩盖内容变化。需要比较内容时请使用 [diffline](diffline.md) 或 [hashx](hashx.md)。

[完整参数、结果与退出码](../../tools/newerx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)

## 用文件传入参数

将参数写入 `args.rsp`，在命令行用 `@args.rsp` 读取。嵌套的文件名也从当前工作目录查找。Unix 先进入链接指向的目录再处理 `..`。位置复核只重放成功结果，不重读文件，也不重复计费。被拒绝的替换不能在复核时再次展开。

一次命令的响应文件合计最多 8 MiB、65,536 个分词、4,096 次引用。重复引用也计入，超限返回 2。遇到限制时可去掉重复引用、缩短清单或分批运行。
