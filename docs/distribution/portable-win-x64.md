# xutils（Windows x64）

在 PowerShell 中进入解压目录。请保留 `bin` 中的 DLL。

```powershell
.\bin\encx.exe -q README.zh-CN.md
.\bin\encx.exe --help
```

要从其他目录运行这些命令，可在当前窗口加入 `bin`。

```powershell
$env:Path = "$(Resolve-Path -LiteralPath .\bin);$env:Path"
```

升级时校验新包，解压到新目录后切换 `PATH`。删除旧目录前，先确认其中没有自己的文件。

## 依赖与许可

`gitrecent` 和 `gitwhy` 依赖 Git。遇到 `VCRUNTIME140` 或 `MSVCP140` 缺失时，请安装 [Visual C++ x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)。

`versions.json` 记录各命令的版本。项目许可见 `LICENSE`，第三方许可和相关材料见 `materials`。另见 [Encx 重链说明](materials/encx/relink/README.zh-CN.md)。
