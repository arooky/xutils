# 发行 xutils

从 `arooky/xutils` 的 `master` 构建。正式标签 `xutils-v年.月.日` 直接指向通过验收的候选提交。GitHub Release 只上传两份整套便携包和一份校验清单。

| 用户如何获取 | 发布内容 | 位置 |
| --- | --- | --- |
| Windows 安装单个命令或整套工具 | 每个工具的 ZIP、Scoop 清单和套件依赖包 | 同仓 `gh-pages` 提供 ZIP，`master` 的 `bucket/` 提供清单 |
| Linux 安装单个命令或整套工具 | amd64 的 DEB、元包和签名 APT 索引 | 同仓 `gh-pages` 的 `apt/` |
| 便携使用 | Windows x64 ZIP、Linux x64 tar.gz 和 `SHA256SUMS` | 同一条 GitHub Release |

单个命令用独立版本号。整套工具用不补零的日期，须晚于上一版。相同版本复用已经核准的原件，程序、运行库或许可材料变更需要交付时，先递增相应版本。软件源保留上一版被替换的包，供尚未刷新索引的用户使用。完整站点快照 `site.tar` 随审核件私存。

## 首次公开前

1. 核对[仓库身份](../../distribution.toml)。在 GitHub 仓库页面核对 About，建议写作“用于开发和故障排查的命令行工具集，支持 Windows 和 Linux”。检查将公开的分支、历史、标签、文件、工作流与既有工件。确认没有个人路径、凭据、私有材料和未获准公开的内容。整理 Git 历史与开放仓库分别取得授权。
2. 在本机审阅实际 README、安装和更新步骤、[首发稿](../distribution/changes.md)、两个整套包与校验清单。确认公开范围后才开放仓库。公开仓库的工作流日志和候选工件也应按公开内容检查。
3. 正式发布要求项目仓库已公开。确认分支保护允许指定身份更新软件源和 Scoop，核对 Pages 容量与下载条件。`gh-pages` 存放软件包，会增加完整克隆的体积。仓库开放、云端构建、正式发行和渠道更新分别授权。

## 准备一次发行

只在本机试装时跳到[离线演练](#仅做离线演练)。正式发行前按[规范 §11](../conventions.md#11-ci-与发布流程)完成检查。首发使用[首发稿](../distribution/changes.md)。更新版对照实际提交和 [CHANGELOG](../../CHANGELOG.md) 编写 `docs/distribution/updates/<年.月.日>.md`，说明受影响的用户、变化和升级操作。

APT 首次配置只编辑 [apt.md.in](../distribution/apt.md.in)。模板或站点地址变化后运行 `python -B scripts/dev.py sync-apt`，同步 README 和安装指南中标记内的内容。GitHub 直接显示这两份 Markdown，使用时需输入从独立可信渠道核准的主密钥指纹。下载页和软件源说明由同一模板生成，正式版写入本次签名指纹。没有正式指纹时不发布安装指引。

### 取得候选

以下命令在 Linux 或 WSL 的仓库根目录用 Bash 执行，需要 Python 3.12+、PowerShell 7、GnuPG 和 Debian 打包工具。

从通过验收的[手动候选](ci.md#获取手动候选)核实运行编号 `run_id`、源码提交和内部 `SHA256SUMS` 文件的摘要 `sums_sha256`。在相同提交的干净主干上指定套件日期 `suite_date`，通过 `XUTILS_ACTIONS_TOKEN` 提供仅有 Actions 读取权限的令牌。

```bash
work="dist/xutils-${suite_date:?}"
prepare=(python3 -B scripts/delivery.py prepare --out "$work" --date "$suite_date"
         --run "${run_id:?}" --sha256 "${sums_sha256:?}")
```

**仅更新版**追加上次发布保存的 `registry_sha256`。预览和签名都要联网核对并复用旧包，不能用从当前站点临时计算的摘要代替。

```bash
prepare+=(--registry-sha256 "${registry_sha256:?}")
```

### 本机预览与正式签名

运行 `prepare` 联网下载并核对同一轮的两份候选，在 `$work/candidate` 保留原件，在 `$work/preview` 生成临时密钥签名的预览。中断后用相同参数重试，已有原件会重新核验，已生成的目录不会被覆盖。

```bash
"${prepare[@]}"
```

打开 `$work/preview/预览.html` 对照首页、安装、发行正文和实际附件，再看 `site/index.html` 的下载入口。预览隐藏测试源的安装命令。程序、运行库、重链材料或复用原件含开发路径时停止。

正式签名只在受控 Linux 本机进行。使用专用 `GNUPGHOME`（权限 0700）和独立核准的 `XUTILS_APT_FINGERPRINT`。保留只读令牌，沿用原参数。脚本联网复核候选来源、有效期和本机原件，签名结果写入 `$work/stage`。轮换密钥需单独安排。

```bash
"${prepare[@]}" --production
```

从正式签名结果核准 `review_sha256`，与 `$work/stage/review.json` 的 SHA256 比对。保留这份摘要，离线核验附件、清单、站点快照、签名和真实包。

```bash
publish=(python3 -B scripts/publish.py --stage "${work:?}/stage" --sha256 "${review_sha256:?}")
"${publish[@]}" check
```

### 隔离验证

- Windows 使用 `pwsh -NoProfile -File scripts/tests/scoop-lifecycle.ps1 -Stage <本版目录> -PreviousStage <含较低版本的目录>`。只使用本机可信 Scoop 副本和已核验的 Hashx 旧件。核对真实升级、30 个入口、卸载时保留指定工具和错误摘要拒绝。
- 在 Ubuntu 普通用户下设置已核准的 `XUTILS_APT_FINGERPRINT`，运行 `bash scripts/tests/apt-lifecycle.sh <本版Linux便携包解压目录> <审核目录>/site --previous-payload <含旧版Recentx与Waitx的解压目录>`。使用断网命名空间和临时安装根。旧元包仅模拟依赖。无旧件时可省略最后一组选项，此时只验证合成升级，不能当作真实跨版证据。
- 分别解压两端的整套包，按包内的 [Windows 说明](../distribution/portable-win-x64.md)和 [Linux 说明](../distribution/portable-linux-x64.md)实际运行示例。核对运行路径、依赖、许可和重链材料，避免误用 PATH 上的旧版。
- 正式发布前出示实际发行说明、附件及最终摘要，取得批准。校验和只能确认文件是否匹配，发布者身份需独立核实。

## 审核与正式发布

正式审核件及其摘要获准后，使用只限当前仓库的 `XUTILS_RELEASE_TOKEN`。写入需要 Contents 写权限。沿用离线核验的 `publish` 参数和已核准的正式指纹，先创建草稿。脚本核对主干、标签和正文，补传缺失的三项附件，遇到冲突立即停止。

```bash
publish+=(--approved "arooky/xutils@${suite_date:?}")
"${publish[@]}" draft
```

核对草稿和返回的发行编号 `release_id`。正式发布获准后执行 `finish`。脚本发布这一份草稿，复核标签、提交和附件。保存输出的 `registry_sha256` 供下一版使用。

```bash
publish+=(--release-id "${release_id:?}")
"${publish[@]}" finish
```

渠道更新获准后运行 `channels`。它将软件源写入 `gh-pages`，逐项核对线上文件，通过后更新 `master` 的 `bucket/`，再确认最新发行和两个分支。主干不存放二进制包。

```bash
"${publish[@]}" channels
```

- 首次创建 `gh-pages` 后，在 Pages 设置中选择该分支的根目录。站点尚未生效、网络中断或内容不符时，Scoop 不会提前更新。核实部署后只重试 `channels`，已完成的写入会被识别。
- 其他步骤中断后，以原审核件和原参数重试对应动作。来源、分支或内容冲突时先查明原因，禁止强推或移动标签。
- 软件源和 Scoop 分开授权时，依次用 `site` 和 `scoop` 代替 `channels`。`verify` 只读核对在线结果。分别在 Windows 与 Linux 试装、更新后再宣布渠道可用。WinGet 仅生成本地待审清单。

## 仅做离线演练

已有双平台内部便携包时，用 `preview` 和 `check` 按首发生成并核验预览。把第一条命令输出的 `review_sha256` 记为 `preview_sha256`，核验后按[隔离验证](#隔离验证)试装。加上 `--registry-sha256` 的更新版预览会联网。

```bash
python3 -B scripts/delivery.py preview --portable "${portable:?}" --out "${preview:?}" \
  --date "${suite_date:?}" --sha256 "${sums_sha256:?}"
python3 -B scripts/publish.py check --stage "${preview:?}" --sha256 "${preview_sha256:?}"
```
