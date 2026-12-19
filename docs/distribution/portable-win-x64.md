# xutils · Windows 11 x64

先用同一发行版的 `SHA256SUMS` 核对 ZIP，校验通过后再完整解压到空目录。30 个命令都在 `bin` 目录里，请保留同目录的 DLL。

## 在 PowerShell 中试用

先进入解压后包含本文件的目录，列出 `bin` 中最大的 5 个文件，再查看本说明的编码和换行格式。

```powershell
.\bin\sizex.exe --top-files 5 .\bin
.\bin\encx.exe .\README.zh-CN.md
```

想从其他目录直接输入命令名，可以临时修改当前窗口的 PATH。关闭窗口后失效。

```powershell
$env:Path = "$(Resolve-Path -LiteralPath .\bin);$env:Path"
sizex --help
```

## 更新和卸载

校验新版 ZIP 后解压到新目录，试用后将 PATH 切换到新的 `bin`。用 `Get-Command sizex -All` 查看当前命令来自哪个目录，运行 `sizex --version` 核对版本。卸载时从用户 PATH 移除自己添加的目录，再删除对应的解压文件夹。

## 依赖与许可

`gitrecent` 和 `gitwhy` 需要 Git。缺少 `VCRUNTIME140` 或 `MSVCP140` 时，请安装 [Visual C++ x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)。

工具版本见 `versions.json`，项目许可见 `LICENSE`，第三方许可和依赖见 `materials`。另见 [Encx 重链说明](materials/encx/relink/README.zh-CN.md)。
