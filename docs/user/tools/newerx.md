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

## 使用提示

复制时保留的时间戳可能掩盖内容变化。需要比较内容时请使用 [diffline](diffline.md) 或 [hashx](hashx.md)。

[完整参数、结果与退出码](../../tools/newerx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
