# 获得、安装与更新

## 单独安装一个命令

只用一个工具时，在 [Releases](https://github.com/arooky/xutils/releases) 选择对应平台、包含该工具的发行记录。每个 ZIP 只含一个工具及它自己的依赖和材料。想直接运行时，按同页 `SHA256SUMS` 核对 ZIP，完整解压到独立目录。不要把两个工具的 DLL 混到一起。Linux 解压时保留执行权限。

想用命令安装、更新和卸载时，用可信仓库 `scripts` 里的脚本和同目录的平台清单，或者从同一平台发行页下载这两个文件。不需要下载全部工具、克隆源码或安装 Python。在线下载需要已登录且有私库读取权限的 [GitHub CLI](https://cli.github.com/manual/gh_release_download)。脚本按清单中的标签和包名只取指定 ZIP，核对 SHA-256 后才解压并实跑版本。清单和脚本都要来自可信来源，校验和不证明发布者身份。

### Windows x64

需要 PowerShell 7。把 `install.ps1` 和 `win-x64.tsv` 放在同一个目录，例如 `C:\Downloads\xutils`。在 PowerShell 中运行以下命令。

```powershell
pwsh -NoProfile -File 'C:\Downloads\xutils\install.ps1' whichx
& "$env:LOCALAPPDATA\xutils\whichx\whichx.exe" --version
```

每个工具独占 `%LOCALAPPDATA%\xutils\<工具名>`，可用 `-Root` 指定其他本地绝对目录。默认保留现有命令查找顺序。希望直接输入工具名时，安装或更新时加 `-AddToPath`；仅新增该工具的用户 PATH 项，遇同名命令会拒绝添加。重新登录后用 `Get-Command whichx -All` 确认实际命中。卸载只撤销脚本添加的路径。不会接管手工安装或旧平铺目录。离线安装在安装命令后加 `-PackageDir 'D:\Downloads\packages'`，目录里只需清单对应的一份原名 ZIP。

### Linux x64

需要 Bash、GNU coreutils、awk、flock 和 Info-ZIP unzip。把 `install.sh` 和 `linux-x64.tsv` 放在同一目录，例如用户下载目录。以普通用户执行，无需 sudo。

```bash
bash "$HOME/Downloads/install.sh" whichx
"$HOME/.local/bin/whichx" --version
```

默认安装在 `$HOME/.local/share/xutils/<工具名>`，在 `$HOME/.local/bin` 创建一个同名链接。可用 `--root` 和 `--bin-dir` 指定不同的绝对目录。已有同名命令或文件会阻止接管；脚本不修改 shell 启动文件。若命令目录不在 PATH 中，请用完整路径运行。离线安装加 `--package-dir "$HOME/Downloads"`。系统运行库需要与所选工具匹配，见下方平台说明。

### 更新或卸载

更新前先取得较新的同平台脚本和清单（源码用户可同步仓库）。`update` 按手里的清单安装指定版本，不扫描其他工具或自动追踪远端。离线更新使用同样的包目录选项。卸载无需联网。使用自定义安装路径时，后续操作继续提供相同路径。下面两行按需选一行。

```powershell
pwsh -NoProfile -File 'C:\Downloads\xutils\install.ps1' whichx -Action update
pwsh -NoProfile -File 'C:\Downloads\xutils\install.ps1' whichx -Action uninstall
```

```bash
bash "$HOME/Downloads/install.sh" whichx --action update
bash "$HOME/Downloads/install.sh" whichx --action uninstall
```

安装目录中若有新增或修改的文件，更新和卸载会停止。请先核对、移走个人文件并恢复原安装内容。原有离线管理器的目录继续用原管理器维护。

## 便携包

在 [GitHub Releases](https://github.com/arooky/xutils/releases) 中选择 `xutils-v` 套件。每个平台只需一个 ZIP 和同一版本的 `SHA256SUMS`。核对 SHA-256 后完整解压到新目录。无需运行安装程序或配置 Python、Go、.NET SDK，使用绝对路径也无需修改 PATH。不要把新文件直接覆盖到其他项目的命令目录。程序名和各自版本见 `versions.json`。

| 系统 | 下载件 | 运行条件 |
|---|---|---|
| Windows x64 | `xutils-portable-win-x64.zip` | 保留 bin 内的 DLL。部分程序需要 [Microsoft VC v14 x64 运行库](https://learn.microsoft.com/zh-cn/cpp/windows/latest-supported-vc-redist)。 |
| Linux x64 | `xutils-portable-linux-x64.zip` | 使用保留可执行权限的解压工具。需要相容的 glibc、libstdc++ 等系统库。 |

例如解压至 Windows 的 `C:\xutils` 后，PowerShell 中执行 `& "C:\xutils\bin\whichx.exe" --help`。Linux 解压至 `/opt/xutils` 后执行 `/opt/xutils/bin/whichx --help`。请按实际目录替换。Git 查询工具还需要能调用 Git。各工具的确切运行库、许可证及需随附的重链材料见 `materials/<工具名>/`。包内的二进制文件和对象可能带编译诊断路径。更新时先在新目录验证版本，再切换使用路径。

本次 `xutils-v2026.12.12` 的 Linux x64 便携包按 Ubuntu 26.04 环境验收。运行全部工具需要 glibc 提供 GLIBC_2.38、libstdc++ 提供 GLIBCXX_3.4.34 和 CXXABI_1.3.15 等符号。其中 Headx 用到 GLIBCXX_3.4.34。Ubuntu 24.04 的云端运行环境未能通过该程序的版本探测。旧系统请使用与本机运行库相容的源码构建，不要手工替换系统库。

## 源码与完整离线分发目录

下面的私有安装管理命令仅适用于包含 `index.json`、`packages` 与管理器的完整离线目录。普通用户使用便携 ZIP 即可。

## 先确认拿到的是什么

- **Git 源码**用于阅读、构建与开发。克隆仓库不会把命令装入 PATH；构建入口见[开发导航](../development/README.md)。
- **已验收离线分发包**包含可运行程序及依赖、许可、来源与校验信息。向提供方索取完整分发目录和可信校验信息；本页不提供尚未确立的公开下载地址。目录中应有 `README.zh-CN.md`、`index.json`、`SHA256SUMS`、`release-package.py` 和 `packages/`。
- **本机 PATH 中的命令**可能是以前手工复制的另一份程序。拿到新包或切换 Git 分支不会更新它，安装到私有目录也不会自动替换它。

仓库当前源码版本见[首页索引](../../README.md#工具状态30-个独立工具)，已交付版本与状态见交付基线；选择安装时以手中可信 `index.json` 的版本、平台和包 hash 为准。`historical-upgrade-fixtures/` 是历史升级测试夹具，不是推荐安装包。GitHub Actions 的候选 artifact 也不等于正式 Release；具体发布条件见[CI/CD 说明](../workflow/ci.md)。

本次日常使用更新包含三十个工具，各提供 Windows x64 和 Linux x64 版本。安装时由管理器从索引选择本平台的当前版本。202 个压缩包里有 60 个当前包，其余用于验证和历史版本兼容。请勿按文件名猜测版本。

## 系统与包内材料

当前离线包提供 Windows x64 与 Linux x64。已有实测环境是 Windows 11 x64 build 26300，以及 Ubuntu 26.04 x86_64 / WSL2 Linux 6.18.58.1 / glibc 2.43；这不是理论最低系统版本，也不表示其他系统都已通过。未提供 macOS 包或支持承诺。每个包的 `dependencies.json` 给出该实物的系统库与 ABI 前提，详见[支持基线](../workflow/distribution.md#支持基线与必要条件)。

Windows 下的七个 C++ 工具 `encx`、`hashx`、`headx`、`ownx`、`pidofx`、`proctree` 和 `watchfile` 需要 MSVC v14 x64 动态运行库，已验收基线为 `14.51.36247.0`。需要时从 Microsoft 官方取得符合要求的运行库。安装器只预检必要条件，不安装系统组件。NativeAOT 程序无需另装托管 .NET 运行时。两平台都应核对包内的系统依赖说明。

保留完整解包目录以及 `LICENSE`、`licenses/`、`dependencies.json`、`third-party.json` 和 `provenance.json`。Windows 上，`encx` 须保留同目录的 `iconv-2.dll` 及 `relink/` 材料，`hashx` 须保留 `blake3.dll`、`sqlite3.dll` 和 `libcrypto-3-x64.dll`，`watchfile` 须保留 `libcrypto-3-x64.dll`。各包独立解压，避免把同名库混用。通过可信渠道取得索引、校验器和校验信息。

## 一条命令安装到私有目录

需要 Python 3.11 或更新版本，无需 pip。随包的管理脚本提供 `setup`。给出完整 bundle、工具名和私有根，就会识别 Windows/Linux x64，选中索引中唯一 current，验证完整目录、包和必要系统依赖，然后安装或更新。历史夹具、`previous-packages/` 及目录中其他 ZIP 都不参与选择；有歧义或没有 current 时直接拒绝。

本批 202 包与上一批 142 包均随附管理器。下例的 `$manager` 指向 `$bundle` 内的 `release-package.py`，可先运行 `python $manager setup --help`。20261202 的 100 包冻结目录自带旧脚本，缺少 setup。使用该历史目录时须另取可信新版管理器，放在独立目录，保留原包和完整校验。

以下为 PowerShell 7 的 Windows x64 例子。先把bundle行换成自己取得的可信目录；示例创建新的临时私有根，适合试用。正式使用时把 `$root` 改为你拥有的绝对路径，其父目录必须存在；根须尚不存在，或已由本安装器初始化。不要填现有平铺 `bin`、其他安装目录或经过符号链接/junction 的路径。

```powershell
$bundle = 'D:\Downloads\xutils-bundle'
$manager = Join-Path $bundle 'release-package.py'
$root = Join-Path $env:TEMP ('xutils-demo-' + [guid]::NewGuid().ToString('N'))
python $manager setup --bundle $bundle --tool whichx --root $root
if ($LASTEXITCODE -ne 0) { throw '安装失败，查看 stderr 后排查' }
$status = python $manager status --root $root --tool whichx | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw '状态校验失败' }
& $status.executable --version
& $status.executable -h
```

逐条执行，任一步报错先停止并排查；PowerShell 用 `$LASTEXITCODE` 查看上一条原生程序退出码。`setup` 不执行程序，成功 stdout 是 JSON，包含 `tool`、`platform`、`version`、`current`、`previous` 和实际 `executable`。`status` 重新校验已安装 current 后返回路径；使用这个绝对路径运行，可以避免 PATH 命中旧版。

安装器不改持久 PATH，不生成全局启动器，也不会替换已有命令。Linux 通常用 `python3`，同样只需 `setup --bundle <可信目录> --tool whichx --root <绝对私有根>`，无需手选 `linux-x64` 或复制版本/hash。本轮随包管理器及旧包与管理器分离的路径按各批次 Windows/Linux 离仓消费证据区分；它们仍需通过可信渠道取得，校验和不提供发布者认证。

Linux Bash 可使用以下完整短例，先改bundle可信路径及需要的私有根。括号在子 shell 内遇错停止，不改变当前终端选项；全部路径引用允许中文和空格。

```bash
(
  set -euo pipefail
  bundle='/absolute/path/xutils-bundle'
  manager="$bundle/release-package.py"
  root="$HOME/xutils-private"
  python3 "$manager" setup --bundle "$bundle" --tool whichx --root "$root"
  executable="$(python3 "$manager" status --root "$root" --tool whichx |
    python3 -c 'import json,sys; print(json.load(sys.stdin)["executable"])')"
  "$executable" --version
  "$executable" --help
)
```

`verify`、`init` 和 `install` 低层命令仍然兼容，用于显式指定独立包、版本和可信 hash，详情见[分发说明](../workflow/distribution.md#构建与复验入口)。Python 仅是管理脚本依赖；安装后的工具按自己的包内系统依赖运行。

## 一次管理多个 xutils 工具

从可信仓库取得同目录的 `scripts/xutils-local.py` 和 `scripts/release-package.py`，在仓库根运行。仅需 Python 3.11 或更新版本。此入口只管理 xutils 的 30 个工具，与上面的 `setup` 共用私有根。它不会修改 PATH、运行被查找的程序或后台检查更新。

先分清两处安装。**受管程序**是私有根里实际激活的版本。**PATH** 是 Python `shutil.which` 找到的第一个可执行文件，可能是另一份平铺安装。即使两个文件字节完全相同，另一份仍标为“另一路径”。只根据受管当前包、前版或本次候选包中的程序 hash 识别外部版本，无法识别时保留命中路径。匹配程序 hash 不代表外部 DLL 或安装目录完整。PowerShell 别名、函数和配置可能改变解析，请同时用 `Get-Command pathx -All` 核实。

以下是 PowerShell 示例。把 `$bundle` 改为已核对来源和校验信息的完整目录。已有受管安装时把 `$root` 换成原绝对路径。首次可用尚不存在的路径，父目录须先存在。不要指向已有平铺 bin 或链接。

```powershell
$local = 'scripts/xutils-local.py'
$root = Join-Path $HOME 'xutils-private'
$bundle = 'D:\Downloads\xutils-bundle'
python $local status --root $root --tool pathx
python $local check --root $root --bundle $bundle --all
python $local update --root $root --bundle $bundle --all --dry-run
```

`status` 和 `check` 默认查看全部工具。前者不需要离线包，后者会校验完整分发、各选中工具唯一的本机 current 及其必要依赖，列出首次安装、升级、已是当前包、同版异包或受管版本更高。两者都不写入。成功退出 0 表示检查完成，有可用升级时也一样。参数错误返回 2，校验或操作失败返回 1，原因写到 stderr。

确认范围后选择以下一种更新方式。每一步都应先检查 `$LASTEXITCODE`，非 0 时停止。

```powershell
python $local update --root $root --bundle $bundle --tool pathx
# 如需安装或更新全部 30 个工具，可改用下一行
python $local update --root $root --bundle $bundle --all
```

`update` 与 `rollback` 必须明确指定 `--tool 名称` 或 `--all`。加 `--dry-run` 只预检，不创建根、不切换版本，也不能保证实际写权限和可用空间。更新拒绝同版异包或降版。回退按每个工具的 previous 切换，`--all` 跳过无前版项，全部没有前版会报错。连续两次回退会在最近两个版本间切换，批量回退可能涉及更早批次更新的工具，请先预演。

```powershell
python $local rollback --root $root --tool pathx --dry-run
# 仅在确认前版后执行
python $local rollback --root $root --tool pathx
```

批量写入前先完成整批预检，每个工具使用独立安装事务。请避免并发写同一私有根。中途遇到写入失败会停止并报告已切换的工具，之前的成功项仍然有效。用 `status` 复核后可重新执行更新，也可只回退指定工具。此处的回退不能恢复独立平铺 bin。

所有命令都支持 `--json`。例如在 Linux 用以下命令读取受管版本及 PATH 命中。

```bash
python3 scripts/xutils-local.py status --root "$HOME/xutils-private" --tool pathx --json
```

每条 `tools[]` 的 `managed`、`previous`、`candidate` 分别是受管当前、前版和本次候选版本，缺失时为 null。`executable` 是可直接调用的受管程序绝对路径。`lookup.path` 是查找到的外部命令路径，`lookup.source` 取 `managed`、`external` 或 `missing`，`lookup.version` 未知时为 null。`action` 记录计划，`changed` 仅在实际切换后为 true。

## 更新和回退

取得可信的新分发目录后，将 `$bundle` 指向它，向**原来的 `$root`** 再执行同一条 `setup`；无需重复 `init`，也无需手工挑包。实际版本必须严格增加；同一包重复安装幂等，同版不同包或降版会拒绝。更新保存独立发布目录后切换 current，不覆盖旧 EXE；失败保留旧 current。更新后再用 `status` 取得路径并运行版本检查。

要回到最近一次激活的版本，在保留原 `$root` 的终端运行：

```powershell
python $manager rollback --root $root --tool whichx
python $manager status --root $root --tool whichx
```

首次安装没有 previous，回退会拒绝，这是正常保护。只有已升级且 previous 完整有效时才会成功切换；之后重新取 status 中的路径运行。安装器只记录最近两个激活状态，不提供任意历史版本一键回退，也不会自动删除历史发布目录。

已有平铺 `bin` 的手工替换是另一种安装方式，不受上述 current/previous 管理。手工更新前先查清命中位置并备份完整旧目录，退出正在使用旧程序的进程，在新目录校验完整新包，再按自己的安装布局替换并确认版本；手工回退恢复完整备份。包工具的 `rollback` 不能回退你手工覆盖的文件。

## 排错

### 命令找不到或仍是旧版本

先检查当前 shell 的解析与 PATH。以下只读命令已在有对应安装的 Windows 环境实跑：

```powershell
Get-Command whichx -All
Get-Command pathx -All
whichx --version
whichx -a pathx
pathx --version
```

`Get-Command` 还能显示 PowerShell 别名与函数；whichx 查询可执行文件路径且不执行目标。若有多份，比较当前选中位置与 `status` 的 executable，先按绝对路径验证新安装，再处理旧 PATH 或别名。不要把源码版本当作本机已安装版本。打开新终端只能重新读取环境，不能替你安装或升级程序。

直接名称查询也适用于独立项目 treex（须已安装）：

```powershell
whichx treex
```

找到时输出路径，找不到时报告未命中；无需改用 `whichx resolve treex` 才能查询。treex 不属于本仓库 30 工具。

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

### 安装或回退失败

先看 stderr，核对包平台、可信 hash、系统依赖和私有根权限。不要把散装文件放入 `releases/` 或 `state/`，自己的数据另放自有目录。异常退出可能留下 `.install.lock`，须确认锁内进程已结束且没有安装进程后再处理；不要根据锁的年龄抢占。更多事务与依赖边界见[离线分发说明](../workflow/distribution.md#安全校验与私有安装)。
