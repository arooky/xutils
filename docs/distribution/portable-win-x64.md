# xutils · Windows 11 x64

完整解压 ZIP，保留 `bin` 中的 DLL。30 个命令都在 `bin` 中，可以直接运行。

## 试用

假设解压目录为 `$HOME\Tools\xutils`。在 PowerShell 中列出最大的 5 个程序或库，再检查本说明的文本编码和换行格式。

```powershell
$root = "$HOME\Tools\xutils"
& "$root\bin\sizex.exe" --top-files 5 "$root\bin"
& "$root\bin\encx.exe" "$root\README.zh-CN.md"
```

要在当前窗口直接输入命令名，运行以下两行。关闭窗口后，这项设置自动失效。

```powershell
$env:Path = "$HOME\Tools\xutils\bin;$env:Path"
sizex --help
```

## 更新和卸载

将新版解压到空目录，改用新版的 `bin`。如果手动设置了用户 PATH，请同步更改。卸载时移除自己添加的 PATH 项，再删除解压目录。

部分命令需要 [Visual C++ x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)。`gitrecent` 和 `gitwhy` 需要 Git。

工具版本见 `versions.json`。项目许可见 `LICENSE`，第三方许可和依赖见 `materials`。Encx 的重链说明见 [materials/encx/relink](materials/encx/relink/README.zh-CN.md)。
