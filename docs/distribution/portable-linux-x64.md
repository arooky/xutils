# xutils · Ubuntu 24.04 和 26.04（amd64）

完整解压 tar.gz 文件，保留执行权限。30 个命令都在 `bin` 中，可以直接运行。

## 试用

假设解压目录为 `$HOME/Tools/xutils`。在 Bash 中列出最大的 5 个程序，再检查本说明的文本编码和换行格式。

```bash
root="$HOME/Tools/xutils"
"$root/bin/sizex" --top-files 5 "$root/bin"
"$root/bin/encx" "$root/README.zh-CN.md"
```

要在当前终端直接输入命令名，运行以下两行。退出此 Shell 后，这项设置自动失效。

```bash
export PATH="$HOME/Tools/xutils/bin:$PATH"
sizex --help
```

## 更新和卸载

将新版解压到空目录，改用新版的 `bin`。如果在 Shell 配置中设置了 PATH，请同步更改。卸载时移除自己添加的 PATH 项，再删除解压目录。

`gitrecent` 和 `gitwhy` 需要 Git。工具版本见 `versions.json`，项目许可见 `LICENSE`，第三方许可和系统依赖见 `materials`。
