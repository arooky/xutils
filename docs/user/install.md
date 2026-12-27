# 安装 xutils

## Windows

适用于 Windows 11 x64。在 PowerShell 中使用 [Scoop](https://scoop.sh/)。首次添加软件源需要 Git。

```powershell
scoop bucket add xutils https://github.com/arooky/scoop-xutils.git
scoop install xutils/encx xutils/waitx
```

安装全部工具用 `scoop install xutils/xutils-all`。

<details>
<summary>已添加同名软件源或装过同名程序</summary>

运行 `scoop bucket list`。如果 `xutils` 已指向上面的仓库，跳过第一行。如果它指向其他仓库，先解决名称冲突。套件依赖通过 `xutils/` 查找软件包。

可用 `scoop list encx` 核对已装包的来源，用 `Get-Command encx -All` 查看终端会选择哪个程序。

</details>

## Linux

APT 软件包支持 Ubuntu 24.04 和 26.04（amd64）。

<details>
<summary>首次安装时添加 xutils APT 软件源</summary>

<!-- xutils:apt (scripts/dev.py sync-apt) -->

需要 APT 2.4 或更新版本（amd64）。

```bash
sudo curl -fsSL https://arooky.github.io/xutils/apt/xutils.sources \
  -o /etc/apt/sources.list.d/xutils.sources
sudo apt update
```

<!-- /xutils:apt -->

</details>

```sh
sudo apt install xutils-encx xutils-waitx
```

安装全部工具用 `sudo apt install xutils-all`。其他 x86-64 发行版可尝试便携包，系统库要求见包内的 `materials`。

## 便携包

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
<summary>Scoop</summary>

先用 `scoop update` 刷新软件源，再用 `scoop update encx` 升级。卸载用 `scoop uninstall encx`。

单独更新或卸载 `xutils-all` 不会同步更新或移除所有工具。可用 `scoop list` 核对来源，再按名称操作。

</details>

<details>
<summary>APT</summary>

单独升级 `encx` 用 `sudo apt install --only-upgrade xutils-encx`。升级套件用 `sudo apt install --only-upgrade xutils-all`，APT 会一并满足新版的最低依赖要求。

移除工具用 `sudo apt remove xutils-encx`，依赖它的套件包也可能被移除。移除 `xutils-all` 后，如需保留 `encx`，先用 `sudo apt-mark manual xutils-encx` 标记，再用 `apt -s autoremove` 预览待清理的依赖。列表可能包含其他软件。

</details>

<details>
<summary>便携包</summary>

将新版解压到新目录，试用后切换 `PATH`。卸载时移除自己添加的 `PATH` 条目，确认目录内没有个人文件后再删除该目录。

</details>

## 排错

- **命令找不到或版本不对**　PowerShell 用 `Get-Command encx -All`，Bash 用 `type -a encx`。核对命中路径与 `encx --version`。排查其他命令时，将 `encx` 换成对应的名称。APT 包来源可用 `apt-cache policy xutils-encx` 查看。
- **缺少运行库**　Windows 缺少 `VCRUNTIME140` 或 `MSVCP140` 时安装 [Visual C++ x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)。Linux 出现 `GLIBC` 或 `GLIBCXX` 错误时，核对包内各工具的 `dependencies.json` 和本机系统库。
- **管道里的中文乱码**　先检查终端和上下游程序的编码。Windows PowerShell 5.1 会在部分管道中转码。可换用 PowerShell 7，或参照[中文管道](tasks.md#检查中文管道)定位问题。
