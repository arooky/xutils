# 发行 xutils

主仓库发布 Windows x64 ZIP、Linux x64 tar.gz 和 `SHA256SUMS`。标签 `xutils-v年.月.日` 指向通过测试的提交。日期不补零，每个工具保留自己的版本。

## 首次公开前

1. 核对[仓库身份](../../distribution.toml)。在 GitHub 仓库页面核对 About，建议写作“用于开发和故障排查的命令行工具集，支持 Windows 和 Linux”。检查将公开的分支、历史、标签、文件、工作流与既有工件。确认没有个人路径、凭据、私有材料和未获准公开的内容。整理 Git 历史与开放仓库分别取得授权。
2. 在本机审阅实际 README、安装和更新步骤、[首发稿](../distribution/changes.md)、两个整套包与校验清单。确认公开范围后才开放仓库。公开仓库的工作流日志和候选工件也应按公开内容检查。
3. 推送、运行工作流、开放仓库、正式发布和更新渠道分别取得授权。可以在私有仓库完成双平台测试和下载。项目公开后再发布正式版本。首次公开只展示便携包。各渠道实际可用后，再将对应的安装、升级和卸载说明加入 README、安装指南和下载页。

## 取得候选

在[双平台构建](ci.md#获取手动候选)通过后，记录运行 ID、完整提交 SHA、套件日期与运行摘要中的 `SHA256SUMS` 摘要。以下 Bash 示例使用变量 `run_id`、`commit`、`suite_date` 和 `sums_sha256`。在对应发行提交运行脚本，使用 Python 3.12 或更新版本。

下载时通过 `XUTILS_ACTIONS_TOKEN` 提供项目 Actions 读取权限。输出目录须为新目录。

```bash
out="dist/xutils-${suite_date:?}"
python3 -B scripts/candidate.py --run "${run_id:?}" --out "$out" --sha256 "${sums_sha256:?}"
```

也可从该次运行下载并解压 `release` 工件。以下命令只读本地文件。加 `--smoke` 会运行本机平台的每个命令，须先确认来源。

```bash
python3 -B scripts/delivery.py check --out "$out" --sums-sha256 "${sums_sha256:?}" --commit "${commit:?}"
```

保留这三个文件和核对过的摘要即可。云端工件过期不影响后续发布。若原件已经丢失且工件过期，重新构建。

## 审核与正式发布

首发使用[首发稿](../distribution/changes.md)。更新时编写 `docs/distribution/updates/<年.月.日>.md`，更新版预览加 `--update`。发布时只根据早于目标日期的正式版本选择说明。在有 PowerShell 7 的机器上可独立预览仓库文档、发行说明和下载页。

```bash
python3 -B scripts/delivery.py preview --date "$suite_date" --out "dist/preview-$suite_date"
```

按[规范 §11](../conventions.md#11-ci-与发布流程)复核后，通过 `XUTILS_RELEASE_TOKEN` 提供项目 Contents 写入权限。创建草稿和正式发布分两步执行。

```bash
python3 -B scripts/publish.py draft --out "$out" --sha256 "$sums_sha256"
```

核对 GitHub 草稿的提交、日期、说明和三个附件。获准后发布同一草稿。

```bash
python3 -B scripts/publish.py finish --out "$out" --sha256 "$sums_sha256"
```

中断后可用相同参数重试。草稿只补缺失的附件。发现已存在的同名附件摘要不同、标签指向其他提交或说明被改动时，先核对差异。发布不修改主分支，不要求配置软件源。

## 独立更新渠道

从已核验的正式附件解压到新目录。示例中的 `windows` 和 `linux` 各自包含 `bin/`、`materials/` 和 `versions.json`。允许跳过中间发行，直接从各渠道实际已发布的版本更新。工具的程序、运行库或许可材料需要更新时递增该工具版本。已发布的同版本单品保持原字节。撤下的工具重新发行时递增版本。

### Scoop 和 WinGet

```powershell
python -B scripts/channels/windows.py --payload windows --out scoop --date 2026.12.27
```

首发使用上面的格式。更新时加 `--bucket <上次已发布的 bucket 目录>`。完成隔离验证后，将 `scoop/assets/` 中新增的 ZIP 上传到 `arooky/scoop-xutils` 对应日期的 Release，例如 `xutils-v2026.12.27`。核对下载地址及摘要，再以 `scoop/bucket/` 更新该仓库的清单。Git 只保存清单和仓库说明。

WinGet 可使用同一批公开 ZIP 的固定地址。按实际需要向社区提交清单，单独取得授权。

### APT

在受控 Linux 或 WSL 环境准备 GnuPG、dpkg-dev 和维护者签名密钥。

```bash
python3 -B scripts/channels/linux.py --payload linux --date "$suite_date" --out apt --key "${signing_key:?}"
```

更新时加 `--previous <上次实际部署的完整 apt 目录>`。脚本校验旧索引的签名和包摘要，复用同版本包，生成新索引并签名。保留上一份索引引用的旧包，供缓存该索引的客户端使用。

验证后单独部署新生成的 `apt/` 到 `https://arooky.github.io/xutils/apt/`。采用 GitHub Pages 时可将预览目录下的 `site/` 作为静态站点根目录，将验证后的 `apt/` 放入该目录，核对站点容量和文件清单后再发布。仅部署公开文件，保留已上线的其他页面。私钥留在本机。下载页、README 与安装指南的首次配置统一维护 [apt.md.in](../distribution/apt.md.in)，上线时在 README 和安装指南用 `<!-- xutils:apt (scripts/dev.py sync-apt) -->` 与 `<!-- /xutils:apt -->` 标记配置段，在下载页模板放置 `@APT_GUIDE@`。编辑模板后运行 `python -B scripts/dev.py sync-apt`。

## 隔离验证

- Windows 使用 PowerShell 7.4+ 和本机 Scoop 副本。运行 `pwsh -File scripts/tests/scoop-lifecycle.ps1 -Stage scoop`。升级加 `-PreviousStage <旧目录>`，可用 `-Assets <缓存目录>` 提供复用的 ZIP。
- Linux 使用能创建断网用户命名空间的普通用户。运行 `bash scripts/tests/apt-lifecycle.sh apt linux`，将新制包的安装内容与本次 Linux 便携目录核对。更新时加 `--previous <上次部署的 apt 目录>`，复用包须与旧 DEB 逐字节一致。

首发验证安装、运行和卸载。更新时用实际存在的新旧版本验证升级，新增工具走首次安装。渠道失败只处理该渠道，沿用相同的正式发行包。
