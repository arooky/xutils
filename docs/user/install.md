# 获得、安装与更新

## 先确认拿到的是什么

- **Git 源码**用于阅读、构建与开发。克隆仓库不会把命令装入 PATH；构建入口见[开发导航](../development/README.md)。
- **已验收离线分发包**包含可运行程序及依赖、许可、来源与校验信息。向提供方索取完整分发目录和可信校验信息；本页不提供尚未确立的公开下载地址。目录中应有 `README.zh-CN.md`、`index.json`、`SHA256SUMS`、`release-package.py` 和 `packages/`。
- **本机 PATH 中的命令**可能是以前手工复制的另一份程序。拿到新包或切换 Git 分支不会更新它，安装到私有目录也不会自动替换它。

仓库当前源码版本见[首页索引](../../README.md#工具状态30-个独立工具)，已交付版本与状态见交付基线；选择安装时以手中可信 `index.json` 的版本、平台和包 hash 为准。`historical-upgrade-fixtures/` 是历史升级测试夹具，不是推荐安装包。GitHub Actions 的候选 artifact 也不等于正式 Release；具体发布条件见[CI/CD 说明](../workflow/ci.md)。

当前本地离线候选为20261202版本补齐批次，包含六个Go工具及Watchfile的新版；推荐安装仍只从60个current条目选择。另有6个历史夹具、14个本批前版和20个继承前版用于验包/升级回退证据，均不作为推荐current，不按目录中的任意ZIP猜最新版本。该候选不提供新的公开下载地址，也不会自动更新本机命令。

## 系统与包内材料

当前离线包提供 Windows x64 与 Linux x64。已有实测环境是 Windows 11 x64 build 26300，以及 Ubuntu 26.04 x86_64 / WSL2 Linux 6.18.58.1 / glibc 2.43；这不是理论最低系统版本，也不表示其他系统都已通过。未提供 macOS 包或支持承诺。每个包的 `dependencies.json` 给出该实物的系统库与 ABI 前提，详见[支持基线](../workflow/distribution.md#支持基线与必要条件)。

Windows 的 ownx、pidofx、watchfile 需要 MSVC v14 x64 动态运行库，已验收基线为 `14.51.36247.0`；需要时从 Microsoft 官方取得符合要求的运行库。包工具只做必要条件预检，不安装系统组件。NativeAOT 程序无需另装托管 .NET 运行时，但仍需包中声明的系统库；Linux 也应逐包核对依赖。

保留整个包及其解包目录：包括必需 DLL、`LICENSE`、`licenses/`、`dependencies.json`、`third-party.json`、`provenance.json` 等材料。尤其 Windows watchfile 的 OpenSSL DLL 和 Windows encx 的 `relink/` 重链材料必须保留。不要只取一个 EXE 就把它当成完整分发。校验和只证明内容完整性；索引、校验器及校验信息须来自可信渠道。

## 一条命令安装到私有目录

需要 Python 3.11 或更新版本，无需 pip。本轮可信管理脚本新增 `setup`：给出完整 bundle、工具名和私有根，就会识别 Windows/Linux x64，选中索引中唯一 current，验证完整目录、包和必要系统依赖，然后安装或更新。历史夹具、`previous-packages/` 及目录中其他 ZIP 都不参与选择；有歧义或没有 current 时直接拒绝。

**20261202 的100包冻结目录保持原字节，其自带旧脚本没有 setup。** 使用该目录时，另向可信提供方取得本轮 `release-package.py`，放在独立管理目录；下例 `$manager` 指向这份新版脚本，`$bundle` 指向原完整目录。新生成的 bundle 已自带新版脚本时，`$manager` 也可指向其中的 `release-package.py`。可先运行 `python $manager setup --help` 确认入口；不要为了添加命令直接改冻结 bundle 或跳过其校验。

以下为 PowerShell 7 的 Windows x64 例子。先把前两行换成自己取得的可信目录/脚本；示例创建新的临时私有根，适合试用。正式使用时把 `$root` 改为你拥有的绝对路径，其父目录必须存在；根须尚不存在，或已由本安装器初始化。不要填现有平铺 `bin`、其他安装目录或经过符号链接/junction 的路径。

```powershell
$bundle = 'D:\Downloads\xutils-bundle'
$manager = 'D:\Downloads\xutils-manager\release-package.py'
$root = Join-Path $env:TEMP ('xutils-demo-' + [guid]::NewGuid().ToString('N'))
python $manager setup --bundle $bundle --tool whichx --root $root
if ($LASTEXITCODE -ne 0) { throw '安装失败，查看 stderr 后排查' }
$status = python $manager status --root $root --tool whichx | ConvertFrom-Json
if ($LASTEXITCODE -ne 0) { throw '状态校验失败' }
& $status.executable --version
& $status.executable -h
```

逐条执行，任一步报错先停止并排查；PowerShell 用 `$LASTEXITCODE` 查看上一条原生程序退出码。`setup` 不执行程序，成功 stdout 是 JSON，包含 `tool`、`platform`、`version`、`current`、`previous` 和实际 `executable`。`status` 重新校验已安装 current 后返回路径；使用这个绝对路径运行，可以避免 PATH 命中旧版。

安装器不改持久 PATH，不生成全局启动器，也不会替换已有命令。Linux 通常用 `python3`，同样只需 `setup --bundle <可信目录> --tool whichx --root <绝对私有根>`，无需手选 `linux-x64` 或复制版本/hash。管理脚本和冻结 bundle 分离的路径已分别在 Windows/Linux 离仓消费验证；它们仍需通过可信渠道取得，校验和不提供发布者认证。

Linux Bash 可使用以下完整短例，先改前两行可信路径及需要的私有根。括号在子 shell 内遇错停止，不改变当前终端选项；全部路径引用允许中文和空格。

```bash
(
  set -euo pipefail
  bundle='/absolute/path/xutils-bundle'
  manager='/absolute/path/xutils-manager/release-package.py'
  root="$HOME/xutils-private"
  python3 "$manager" setup --bundle "$bundle" --tool whichx --root "$root"
  executable="$(python3 "$manager" status --root "$root" --tool whichx |
    python3 -c 'import json,sys; print(json.load(sys.stdin)["executable"])')"
  "$executable" --version
  "$executable" --help
)
```

`verify`、`init` 和 `install` 低层命令仍然兼容，用于显式指定独立包、版本和可信 hash，详情见[分发说明](../workflow/distribution.md#构建与复验入口)。Python 仅是管理脚本依赖；安装后的工具按自己的包内系统依赖运行。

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

先按上一节确认实际命中与版本，排除旧安装。当前 pathx 的中文输入输出修复已进入已交付版本；可用纯字符串操作复查：

```powershell
pathx normalize '资料/../示例.txt'
```

预期为 `示例.txt`，不读写文件。若终端显示异常，分别查看直接终端、管道与重定向的表现，核对 shell/编辑器读取编码；现代工具的标准流按 UTF-8 输出，旧 PowerShell 或接收程序的转码也可能影响显示。文件本身疑似编码不对时先用 encx 的只读 inspect，确认后再决定是否转换，不靠切换系统代码页掩盖版本问题。报告问题时附实际 EXE 路径、版本、shell、输入、退出码及分开的 stdout/stderr；可用 `--no-color` 排除颜色干扰。

### 安装或回退失败

先看 stderr，核对包平台、可信 hash、系统依赖和私有根权限。不要把散装文件放入 `releases/` 或 `state/`，自己的数据另放自有目录。异常退出可能留下 `.install.lock`，须确认锁内进程已结束且没有安装进程后再处理；不要根据锁的年龄抢占。更多事务与依赖边界见[离线分发说明](../workflow/distribution.md#安全校验与私有安装)。
