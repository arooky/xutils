# emptyx · 定位空文件和空目录

只读查找当前目录树里的零字节文件。结果为空时也能成功退出。

```sh
emptyx --kind file .
```

## 筛选指定目录

在 `demo` 下创建空文件 `empty.txt`、空目录 `cache` 和 `build`。

```sh
emptyx --kind file demo
```

找到长度为零的文件。只含空格或换行的文件仍占字节。

## 只找空目录并忽略构建目录

```sh
emptyx --kind dir --exclude build demo
```

检查结果中有 cache，且不列出 build。

## 使用提示

工具只列出候选。空文件可能是程序依赖的标记，处理前要核对用途。

[完整参数、结果与退出码](../../tools/emptyx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
