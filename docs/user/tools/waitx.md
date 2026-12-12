# waitx · 等待文件就绪

只检查一次当前目录是否存在。条件不满足时返回 1，不持续等待。

```sh
waitx --once file .
```

## 检查上游生成的文件

假设上游任务完成后会生成 `ready.txt`。先在演示目录建一个同名文件，验证就绪分支。

```sh
waitx --once file ready.txt
```

只检查一次。文件已经存在时显示 `ready`，立即成功。

## 给等待设置期限

```sh
waitx --timeout 2s file ready.txt
```

如果文件还没出现，最多等待两秒。超过期限返回 124。

## 等待文件停止变化

在练习目录准备一份可读的 ready.txt。

~~~sh
waitx file ready.txt --stable-for 500ms --interval 100ms --timeout 5s
~~~

至少两次观察中，同一普通文件的长度和修改时间保持不变，持续半秒后才成功。文件被替换、消失或不满足附加的 --contains 要求时重新计时。空文件也可以稳定。不能与 --once 或 --invert 合用。机器输出增加 stable_for_ms。观察间隔内发生又恢复的变动可能无法发现。

## 使用提示

存在不代表写完。由生产方在完成写入后单独创建就绪标记，可以避免过早读取。

[完整参数、结果与退出码](../../tools/waitx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
