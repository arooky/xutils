# 安装 xutils

## 便携包

Linux x86-64 的系统库要求见包内的 `materials`。

适用于 Windows 11 x64。

从[同一次发行](https://github.com/arooky/xutils/releases/latest)下载 `SHA256SUMS` 和对应的压缩包。将两份文件放在同一个空目录，核对压缩包的 SHA-256 后再解压。

| 平台 | 压缩包 | 在解压目录中运行 |
| --- | --- | --- |
| Windows x64 | `xutils-版本-windows-x64.zip` | `.\bin\encx.exe --help` |
| Linux x64 | `xutils-版本-linux-x64.tar.gz` | `./bin/encx --help` |

**Windows**　在 PowerShell 中比对以下两条命令显示的摘要。文件名须与清单对应，十六进制字母不区分大小写。

```powershell
Get-FileHash .\xutils-*-windows-x64.zip -Algorithm SHA256
Select-String 'windows-x64\.zip$' .\SHA256SUMS
```

**Linux**　使用 GNU coreutils，确认下载的文件名对应的结果为 `OK` 或本地化的成功提示。

```sh
sha256sum --ignore-missing --check SHA256SUMS
```

校验失败或找不到对应条目时请停止。完整解压到新目录，保留 Windows 的 DLL 和 Linux 的执行权限。需要从其他目录调用时，将 `bin` 加入 `PATH`。

`gitrecent` 和 `gitwhy` 需要 Git。

## 更新与卸载

<details>
<summary>便携包</summary>

将新版解压到新目录，试用后切换 `PATH`。卸载时移除自己添加的 `PATH` 条目，确认目录内没有个人文件后再删除该目录。

</details>

## 排错

- **命令找不到或版本不对**　PowerShell 用 `Get-Command encx -All`，Bash 用 `type -a encx`。核对命中路径与 `encx --version`。排查其他命令时，将 `encx` 换成对应的名称。
- **缺少运行库**　Windows 缺少 `VCRUNTIME140` 或 `MSVCP140` 时安装 [Visual C++ x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)。Linux 出现 `GLIBC` 或 `GLIBCXX` 错误时，核对包内各工具的 `dependencies.json` 和本机系统库。
- **管道里的中文乱码**　先检查终端和上下游程序的编码。Windows PowerShell 5.1 会在部分管道中转码。可换用 PowerShell 7，或参照[中文管道](tasks.md#检查中文管道)定位问题。
