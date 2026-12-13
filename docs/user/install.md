# 安装 xutils

[Windows](#windows) · [Ubuntu](#ubuntu) · [便携包](#便携包)

`xutils-all` 一次安装 30 个命令。安装后直接运行各个命令，例如 `recentx --help`。每个工具有自己的版本号。

<!-- private:start -->
> 首次公开发行前，软件源尚未开放。添加软件源的步骤随发行版生成。已有离线包可直接看[便携包](#便携包)。
<!-- private:end -->

## Windows

适用于 Windows 11 x64。需要 [Scoop](https://scoop.sh/) 和 [Git](https://git-scm.com/downloads/win)。部分工具还需 [Visual C++ x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)。

首次安装时，在 PowerShell 中添加名为 `xutils` 的软件源。

<!-- scoop -->
安装整套工具。

```powershell
scoop install xutils/xutils-all
```

**更新**　先刷新软件源，再更新当前用户安装的 xutils 工具。

```powershell
scoop update
$apps = @(scoop list |
    Where-Object { $_.Source -eq 'xutils' -and -not $_.Info } |
    Select-Object -ExpandProperty Name)
if ($apps.Count) { scoop update @apps }
```

列表会跳过全局安装、已锁定版本和其他带状态标记的程序。

**卸载**　`scoop uninstall xutils-all` 会保留各个命令。要连同工具一起卸载，先按更新示例获取 `$apps`，运行 `$apps` 查看名单，确认后再运行 `scoop uninstall @apps`。

## Ubuntu

适用于 Ubuntu 24.04 和 26.04（amd64）。

<!-- apt -->
<!-- private:start -->
正式签名后，发行仓库的安装指南会提供公钥指纹和添加软件源的命令。
<!-- private:end -->

添加软件源后，安装整套工具。

```bash
sudo apt install xutils-all
```

**更新**　工具会随系统更新。也可以单独升级整套 xutils。

```bash
sudo apt update
sudo apt install --only-upgrade xutils-all
```

**卸载**　`sudo apt remove xutils-all` 会保留各个命令。清理依赖前，用 `sudo apt-mark manual xutils-recentx` 将需要保留的工具标为手动安装。再用 `apt -s autoremove` 查看待移除的依赖。列表可能包含其他软件，确认后再运行 `sudo apt autoremove`。

## 按需安装

只需要部分命令时，添加软件源后直接按名称安装。下表以 `recentx` 和 `sizex` 为例。

| 操作 | Windows · Scoop | Ubuntu · APT |
| --- | --- | --- |
| 安装 | `scoop install xutils/recentx xutils/sizex` | `sudo apt install xutils-recentx xutils-sizex` |
| 更新 | `scoop update` 后运行 `scoop update recentx sizex` | `sudo apt update` 后运行 `sudo apt install --only-upgrade xutils-recentx xutils-sizex` |
| 卸载 | `scoop uninstall recentx sizex` | `sudo apt remove xutils-recentx xutils-sizex` |

Ubuntu 的包名带 `xutils-` 前缀，命令名不带。卸载套装所依赖的工具时，APT 也可能移除 `xutils-all`。

## 便携包

<!-- downloads -->
1. Windows 选 `.zip`，Ubuntu 选 `.tar.gz`。对照同一下载页的 `SHA256SUMS` 核对文件。单个工具的校验记录按命令名、版本和平台区分。
2. 完整解压到空目录。保留 `bin` 下的 DLL 和 Linux 程序的执行权限。把 `bin` 加入用户的 `PATH`，就可以在任意目录运行这些命令。
3. 更新时将新版解压到新目录，改用新版的 `bin`。卸载时从 `PATH` 移除对应目录，再删除解压的文件。

`gitrecent` 和 `gitwhy` 需要 Git。Windows 上如提示缺少 `VCRUNTIME140` 或 `MSVCP140`，请安装 [Visual C++ x64 运行库](https://aka.ms/vs/17/release/vc_redist.x64.exe)。

## 排错

命令找不到或版本没变时，先确认终端正在使用哪一份程序。

| Windows · PowerShell | Ubuntu · Bash |
| --- | --- |
| `Get-Command recentx -All` | `type -a recentx` |

手动安装的旧目录可能排在软件包管理器之前。修改用户的 `PATH` 后，重新打开终端再运行 `recentx --version`。

<!-- private:start -->
### 中文乱码或输入异常

先按上一节核对实际运行的程序路径和版本。下面的命令只处理字符串，应该输出 `示例.txt`，不会读写文件。

```powershell
pathx normalize '资料/../示例.txt'
```

| 在哪里看到乱码 | 先检查什么 |
|---|---|
| 直接运行，或运行后其他命令也开始乱码 | 打开新终端，分别在运行前后试上面的命令。部分旧版 C++ 工具在退出时会留下改变的控制台代码页。当前七个 C++ 工具在正常退出时会恢复代码页，强制结束程序仍可能跳过恢复。 |
| 屏幕正常，管道下游或重定向文件异常 | 分别核对发送程序、Shell 和读取程序的编码。xutils 生成的文本使用 UTF-8，旧版 PowerShell 或接收程序可能再次转码。转发的子进程输出还取决于子进程。 |
| 只有某个文件异常 | 按 [encx 手册](tools/encx.md)先只读查看文件编码、BOM 和换行，结合文件来源判断，再决定是否转换。 |

可用 `--no-color` 排除颜色干扰。无需为排查修改系统默认代码页。反馈时请附程序路径、版本、Shell、可复现的脱敏输入、退出码，并分开提供标准输出与错误输出。

#### Windows PowerShell 5.1 筛不到中文时

先用 `$PSVersionTable.PSVersion` 看版本。若直接运行工具能看到中文，赋给变量或接到下一条命令却出现乱码，先检查 `[Console]::OutputEncoding.CodePage` 和 `$OutputEncoding.CodePage`。在本机 5.1 测试中，前者为 936、后者为 20127 时，中文路径经过管道后没有命中，`logx` 仍正常返回 0。

下面的例子临时使用 UTF-8，结束时恢复两项原值。结果应包含“资料/说明.txt”。开头两个短横线表示没有日志时间和级别。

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

如果还要接其他工具，把上面 `try` 中的示例命令换成实际管道。注意 5.1 的 `>` 在这次实测中写出带 BOM 的 UTF-16LE 文件，即使管道中文已经恢复正常也一样。需要 UTF-8 文件时要单独指定写入编码。在 PowerShell 7 上可先用[中文管道示例](tasks.md#检查中文管道)排查。
