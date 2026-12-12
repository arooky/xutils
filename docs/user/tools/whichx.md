# whichx · 确认终端找到的是哪份程序

电脑上有多份安装时，先查当前进程的 PATH。下面用工具自身举例，也可以把第二个名称换成 git。

```sh
whichx whichx
```

默认只显示优先选中的程序路径，例如 `C:\Tools\whichx.exe`。路径指向旧安装时，打开新窗口并不会替你更新程序。

## 查看所有同名候选

```sh
whichx -a whichx
```

按查找顺序逐项核对目录。要解释选择依据，可给查询增加 `--why`。

## 使用提示

PowerShell 可能优先调用别名、函数或脚本。结果有出入时用 `Get-Command whichx -All` 查看当前会话。文件版本探测不会执行候选。

[完整参数、结果与退出码](../../tools/whichx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
