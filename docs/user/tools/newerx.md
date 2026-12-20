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

将 `input.txt` 和 `output.txt` 换成自己的源文件和构建结果。加 `--tolerance 1s` 会将相差不超过一秒的两侧时间视为相同，返回 1。

复制时保留的时间戳可能掩盖内容变化。需要比较内容时请使用 [diffline](diffline.md) 或 [hashx](hashx.md)。

[完整参数、结果与退出码](../../tools/newerx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
