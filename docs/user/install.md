# 安装 xutils

[Windows · Scoop](#windows) · [Linux · APT](#linux) · [便携包](#便携包) · [排错](#排错)

只用一两个命令就按名称安装。需要全部 30 个命令时，安装 `xutils-all`。临时试用、离线使用或不想添加软件源，可以选[便携包](#便携包)。更新和卸载时沿用安装时的渠道。

安装后直接用命令名查看帮助和版本。例如，装了 `recentx` 就运行 `recentx --help` 和 `recentx --version`。下文的命令名请按实际安装的工具替换。套件用日期标记版本，各工具单独编号。

## Windows

适用于 Windows 11 x64。需要 [Scoop](https://scoop.sh/) 和 [Git](https://git-scm.com/downloads/win)。部分命令还需要 [Visual C++ x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)。

先在 PowerShell 中运行 `scoop bucket list`。套件依赖按 `xutils/工具名` 查找，所以软件源须命名为 `xutils`。已有同名源时，核对仓库地址。来源相同可跳过添加步骤，来源不同先停止，避免从其他源安装同名工具。

没有同名源时运行以下命令。

```powershell
scoop bucket add xutils https://github.com/arooky/xutils.git
```

**安装**　任选一种。命令前的 `xutils/` 指定软件源。若已装过同名程序，先用 `scoop list recentx` 核对来源，再用 `Get-Command recentx -All` 检查实际路径。

```powershell
scoop install xutils/recentx xutils/sizex
```

```powershell
scoop install xutils/xutils-all
```

**更新**　先运行 `scoop update` 刷新软件源。只更新一个命令用 `scoop update recentx`。仅更新 `xutils-all` 不能保证所有已装工具都升级。要更新当前用户从这个源安装的工具，用下面的命令。它会跳过全局安装、锁定版本和其他带状态标记的程序。

```powershell
$apps = @(scoop list |
    Where-Object { $_.Source -eq 'xutils' -and -not $_.Info } |
    Select-Object -ExpandProperty Name)
if ($apps.Count) { scoop update @apps }
```

**卸载**　删除一个命令用 `scoop uninstall sizex`。单独运行 `scoop uninstall xutils-all` 只会删除套件入口，已安装的命令都会保留。

要保留 `recentx` 并移除其他命令，先列出待删除项。要全部移除，把第一行改为 `$keep = @()`。

```powershell
$keep = @('recentx')
$remove = @(scoop list |
    Where-Object { $_.Source -eq 'xutils' -and -not $_.Info -and $_.Name -notin $keep } |
    Select-Object -ExpandProperty Name)
$remove
```

核对名单后，在同一窗口运行 `if ($remove.Count) { scoop uninstall @remove }`。带状态标记和全局安装的程序仍需单独处理。

## Linux

APT 提供 amd64 软件包，以下步骤以 Ubuntu 24.04 和 26.04 为例。用 `dpkg --print-architecture` 确认架构。包名带 `xutils-` 前缀，运行时直接使用工具名。

初次使用请按[添加 APT 软件源](https://arooky.github.io/xutils/apt/)核对公钥指纹、验证签名并更新索引。已有同名源时先确认来源。未使用 APT 的系统可选择[整套便携包](#便携包)，请先核对系统依赖。

**安装**　首次添加软件源成功后，可用 `apt-cache policy xutils-recentx` 核对候选版本和来源。确认后，按需安装几个命令，或安装整套。

```bash
sudo apt install xutils-recentx xutils-sizex
```

```bash
sudo apt install xutils-all
```

**更新**　先运行 `sudo apt update`。更新一个命令用 `sudo apt install --only-upgrade xutils-recentx`。已安装整套时，下面的命令会把套件和不满足新版最低版本要求的依赖一起升级。

```bash
sudo apt install --only-upgrade xutils-all
```

**卸载**　删除一个命令用 `sudo apt remove xutils-sizex`。整套依赖该命令时，APT 也会移除 `xutils-all`，请先看提示。

只移除套件入口用 `sudo apt remove xutils-all`。如果以后清理依赖时还想保留 `recentx`，先把它标为手动安装，再预览清理范围。

```bash
sudo apt-mark manual xutils-recentx
sudo apt remove xutils-all
apt -s autoremove
```

预览可能列出其他软件。确认所有条目都可以删除后再运行 `sudo apt autoremove`。手动安装的工具需逐个指定包名删除。

## 便携包

从[同一版 Release](https://github.com/arooky/xutils/releases/latest)下载 `SHA256SUMS` 和对应系统的整套压缩包，放在同一个空目录中。只需要单个命令时，用 [Scoop](#windows) 或 [APT](#linux) 安装。

| 平台 | 文件 |
| --- | --- |
| Windows x64 | `xutils-日期-windows-x64.zip` |
| Linux x64 | `xutils-日期-linux-x64.tar.gz` |

### 校验 SHA256

在下载目录里运行下方命令。按提示输入压缩包的完整文件名。核对时请看清工具名、版本和平台。校验失败请停止解压，核实来源和版本后重新下载。

**Windows · PowerShell**

```powershell
$name = Read-Host '清单中的文件名'
$file = Split-Path -Leaf $name
$hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file -ErrorAction Stop).Hash
$rows = @(Get-Content -LiteralPath .\SHA256SUMS -ErrorAction Stop |
    Where-Object { ($_ -split '  ', 2)[1] -ceq $name })
if ($rows.Count -ne 1 -or $rows[0] -ne "$hash  $name") { throw 'SHA256 校验失败' }
"校验通过  $file"
```

**Linux · Bash**

```bash
(
  set -eu
  read -r -p '清单中的文件名 ' name
  hash=$(awk -v name="$name" '$2 == name {print $1}' SHA256SUMS)
  [[ $hash =~ ^[a-fA-F0-9]{64}$ ]] || { echo '未找到唯一的 SHA256' >&2; exit 1; }
  printf '%s  %s\n' "$hash" "${name##*/}" | sha256sum --check -
)
```

### 运行、更新和卸载

校验通过后，将压缩包完整解压到空目录。Windows 请保留 `bin` 内的 DLL，避免混用其他版本的同名库。Linux 请保留程序的执行权限。在解压目录里按随包的 `README.zh-CN.md` 试用，无需先改 PATH。

| Windows · PowerShell | Linux · Bash |
| --- | --- |
| `.\bin\recentx.exe --help` | `./bin/recentx --help` |

保留包内的 `LICENSE`、`versions.json` 和 `materials`。各工具的依赖见 `materials/工具名/dependencies.json`，第三方许可和适用的重链材料也在对应目录中。运行工具无需安装开发用 SDK。

- 想从任意位置运行命令，可将解压目录下的 `bin` 加入用户的 `PATH`。
- 更新时先将新版解压到另一目录，试用后切换 `PATH`。需要回退时切回旧目录。
- 卸载时移除自己添加的 `PATH` 项，确认目录中没有自己的文件后再删除解压目录。

`gitrecent` 和 `gitwhy` 需要 Git。

## 排错

### 命令找不到或版本没变

先用可信程序的绝对路径运行 `--version`，再检查当前终端查到的路径、别名和函数。下表以 `recentx` 为例。

| Windows · PowerShell | Linux · Bash |
| --- | --- |
| `Get-Command recentx -All` | `type -a recentx` |

手动安装的旧目录可能排在软件包管理器之前。Scoop 用 `scoop list recentx` 核对已装版本和来源。APT 用 `apt-cache policy xutils-recentx` 比较已装版本和候选版本。修改用户的 `PATH` 后，重新打开终端再运行 `recentx --version`。

### 下载、签名或系统依赖异常

- 摘要不匹配、签名校验失败或无法确认公钥指纹时，停止安装并重新核实发行来源和版本。不要跳过验证。
- Windows 提示缺少 `VCRUNTIME140` 或 `MSVCP140` 时，请安装 [Visual C++ x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)。
- Linux 报 `GLIBC` 或 `GLIBCXX` 符号错误时，先核对系统版本、架构和包内的 `dependencies.json`，不要直接替换系统库。

### 中文乱码或输入异常

先核对实际运行的程序路径和版本。已装 `pathx` 时，可用下面的命令检查中文显示，应该输出 `示例.txt`。它只处理字符串，不会读写文件。

```powershell
pathx normalize '资料/../示例.txt'
```

| 在哪里看到乱码 | 先检查什么 |
|---|---|
| 直接运行，或运行后其他命令也开始乱码 | 打开新终端，分别在运行前后试上面的命令。部分旧版 C++ 工具在退出时会留下改变的控制台代码页。当前七个 C++ 工具在正常退出时会恢复代码页，强制结束程序仍可能跳过恢复。 |
| 屏幕正常，管道下游或重定向文件异常 | 分别核对发送程序、Shell 和读取程序的编码。xutils 生成的文本使用 UTF-8，旧版 PowerShell 或接收程序可能再次转码。转发的子进程输出还取决于子进程。 |
| 只有某个文件异常 | 用 `encx 文件名` 检查编码、BOM 和换行。确认原始编码后再决定是否转换。 |

可用 `--no-color` 排除颜色干扰。无需为排查修改系统默认代码页。反馈时请附程序路径、版本、Shell、可复现的脱敏输入、退出码，并分开提供标准输出与错误输出。

#### Windows PowerShell 5.1 筛不到中文时

先用 `$PSVersionTable.PSVersion` 看版本。若直接运行工具能看到中文，赋给变量或接到下一条命令却出现乱码，先检查 `[Console]::OutputEncoding.CodePage` 和 `$OutputEncoding.CodePage`。在本机 5.1 测试中，前者为 936、后者为 20127 时，中文路径经过管道后没有命中，`logx` 仍正常返回 0。

已装 `pathx` 和 `logx` 时，可临时使用 UTF-8，结束时恢复两项原值。结果应包含“资料”和“说明.txt”。开头两个短横线表示没有日志时间和级别。

```powershell
$previousPipe = $OutputEncoding
$previousScreen = [Console]::OutputEncoding
try {
    $OutputEncoding = [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
    pathx normalize '资料/临时/../说明.txt' | logx --contains 说明 -
} finally {
    $OutputEncoding = $previousPipe
    [Console]::OutputEncoding = $previousScreen
}
```

如果还要接其他工具，把上面 `try` 中的示例命令换成实际管道。注意 5.1 的 `>` 在这次实测中写出带 BOM 的 UTF-16LE 文件，即使管道中文已经恢复正常也一样。需要 UTF-8 文件时要单独指定写入编码。
