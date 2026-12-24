# 发行 xutils

从 `arooky/xutils` 的 `master` 构建。项目首页、手册和安装指南随源码维护。正式标签 `xutils-v年.月.日` 直接指向通过验收的候选提交。

| 用户如何获取 | 发布内容 | 位置 |
| --- | --- | --- |
| Windows 安装单个命令或整套工具 | 每个工具的 ZIP、Scoop 清单和套件依赖包 | 同仓 `gh-pages` 提供 ZIP，`master` 的 `bucket/` 提供清单 |
| Linux 安装单个命令或整套工具 | amd64 的 DEB、元包和签名 APT 索引 | 同仓 `gh-pages` 的 `apt/` |
| 便携使用 | Windows x64 ZIP、Linux x64 tar.gz 和 `SHA256SUMS` | 同一条 GitHub Release |

单个命令用独立版本号。整套工具用不补零的日期，须晚于上一版。相同版本复用已经核准的原件，程序、运行库或许可材料变更需要交付时，先递增相应版本。软件源保留上一版被替换的包，供尚未刷新索引的用户使用。完整站点快照 `site.tar` 随审核件私存。

## 首次公开前

1. 核对[仓库身份](../../distribution.toml)、将公开的分支、历史、标签、文件、工作流与既有工件。确认没有个人路径、凭据、私有材料和未获准公开的内容。整理 Git 历史与开放仓库分别取得授权。
2. 在本机审阅实际 README、安装和更新步骤、[首发稿](../distribution/changes.md)、两个整套包与校验清单。确认公开范围后才开放仓库。公开仓库的工作流日志和候选工件也应按公开内容检查。
3. 正式发布要求项目仓库已公开。确认分支保护允许指定身份更新软件源和 Scoop，核对 Pages 容量与供下载的条件。软件源使用独立的 `gh-pages` 分支，首次写入后选择从该分支根目录发布。该分支会增加完整克隆的体积。仓库开放、云端构建、正式发行和渠道更新均需相应授权。

## 准备一次发行

一次发行只选取一次通过验证的候选。先在本机生成预览，再签名和试装。最终审核件获准后发布 Release，部署软件源并同步 Scoop，最后从两端实装复核。中断后沿用这份审核件，按下方的恢复说明继续。

首发使用 `docs/distribution/changes.md`。后续按[本次变更](../../CHANGELOG.md)编写 `docs/distribution/updates/<年.月.日>.md`，说明哪些用户受影响、有什么改善、升级时需要做什么。用实际提交核对，不重复列出附件。发行前按[规范 §11](../conventions.md#11-ci-与发布流程)完成检查。

### 取得候选

在[手动候选](ci.md#获取手动候选)全部通过后，从同一次运行取得编号 `run_id` 和内部校验文件的 SHA256 `sums_sha256`。在相同提交的干净主干上使用仅有 Actions 读取权限的 `XUTILS_ACTIONS_TOKEN`。以下命令在 Linux 或 WSL 的仓库根目录执行，路径变量指向不同的新目录。

```bash
python3 -B scripts/candidate.py --run "${run_id:?}" --sha256 "${sums_sha256:?}" --out "${candidate:?}"
```

保留外层原件、`portable/` 和来源记录。正式签名前会重新核对身份、期限和摘要。GitHub 自动生成的源码归档与手动上传的三个文件分开计算。

### 本机预览与正式签名

使用 Python 3.12+、PowerShell 7、GnuPG 和 Debian 打包工具。首版已有两端候选时可离线预览。更新版还需提供 `--registry-sha256` 和上次核准的登记摘要，脚本将读取软件源并校验上一版的文件。不可用未经核准的在线值代替保存的摘要。

```bash
python3 -B scripts/delivery.py preview --portable "${candidate:?}/portable" \
  --out "${preview:?}" --date "${suite_date:?}" --sha256 "${sums_sha256:?}"
```

打开 `预览.html` 对照首页、安装、发行正文与实际附件，再查看 `site/index.html` 中的下载入口。预览使用临时密钥，不展示添加测试源的命令。开发路径检查覆盖程序、运行库、重链材料和复用原件。

正式签名在受控 Linux 本机进行。核准专用 `GNUPGHOME`（权限 0700）和独立确认的 `XUTILS_APT_FINGERPRINT`，为上述命令换用全新 `--out`，保留原参数并增加 `--production --run "$run_id"`。此时会复查候选，需要只读令牌。密钥轮换需单独安排。

将正式输出目录和独立核对的审核摘要设为 `stage`、`review_sha256`。离线核对附件、清单、站点快照、签名与真实包。

```bash
python3 -B scripts/publish.py check --stage "${stage:?}" --sha256 "${review_sha256:?}"
```

### 隔离验证

- Windows 使用 `pwsh -NoProfile -File scripts/tests/scoop-lifecycle.ps1 -Stage <本版目录> -PreviousStage <含较低版本的目录>`。只使用本机可信 Scoop 副本和已核验的 Hashx 旧件。核对真实升级、30 个入口、卸载时保留指定工具和错误摘要拒绝。
- 在 Ubuntu 普通用户下设置已核准的 `XUTILS_APT_FINGERPRINT`，运行 `bash scripts/tests/apt-lifecycle.sh <本版Linux便携包解压目录> <审核目录>/site --previous-payload <含旧版Recentx与Waitx的解压目录>`。使用断网命名空间和临时安装根。旧元包仅模拟依赖。无旧件时可省略最后一组选项，此时只验证合成升级，不能当作真实跨版证据。
- 分别解压两端的整套包，按包内的 [Windows 说明](../distribution/portable-win-x64.md)和 [Linux 说明](../distribution/portable-linux-x64.md)实际运行示例。核对运行路径、依赖、许可和重链材料，避免误用 PATH 上的旧版。
- 首次公开前向用户展示实际首页、安装和更新步骤、发行说明、附件及最终摘要，取得批准。在此之前不创建远端仓库、不上传、不部署、不向社区提交。校验和只能确认文件是否匹配，发布者身份需独立核实。

## 审核与正式发布

正式审核件及其摘要获准后，使用只限当前仓库的 `XUTILS_RELEASE_TOKEN`。写入需要 Contents 写权限。所有操作复用同一份审核件和已核准指纹，按顺序分别执行。首步返回草稿编号，后续用 `--release-id` 指定该编号。

```bash
args=(--stage "${stage:?}" --sha256 "${review_sha256:?}" --approved "arooky/xutils@${suite_date:?}")
python3 -B scripts/publish.py draft "${args[@]}"
```

| 操作 | 结果与恢复 |
| --- | --- |
| `draft` | 核对主干、标签和已审正文。只补传缺失的三项附件，已存在的冲突文件不会被覆盖。核对草稿后再确认正式发布 |
| `finish` | 以审核过的源码提交为目标发布草稿，核对正式标签与全部附件。保存本版 `registry_sha256` |
| `site` | 将签名后的站点和包一次写入同仓 `gh-pages`。只快进，不在主干保存二进制文件。首次发布需配置 Pages 并确认站点可用 |
| `scoop` | 先逐项验证在线软件源，再一次更新 `master` 的 `bucket/`。若站点尚未生效，待部署完成后只重试这一步 |
| `verify` | 只读核对最新发行、标签、附件、Scoop 和在线站点。分别从 Windows 与 Linux 验证真实安装及更新后再宣布渠道可用 |

```bash
python3 -B scripts/publish.py finish "${args[@]}" --release-id "${release_id:?}"
```

后续将 `finish` 换为表中对应操作。中断后先用原审核件重试当前动作。来源、分支或已发布内容发生冲突时停止，禁止强推或移动标签。WinGet 只生成本地待审清单。

旧安装器、离线介质和跨版本复验见早期分发记录。
