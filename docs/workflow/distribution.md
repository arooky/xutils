# xutils 分发

从[安装指南](../user/install.md)看用户拿到的内容。这里说明维护者如何从同一组候选制作、核对和发布文件。下半部分仅保留早期离线包的复验依据。

## 文件放在哪里

| 位置 | 内容 |
| --- | --- |
| 私有源码仓库 | 源码、工程测试、签名与发布脚本。[distribution.toml](../../distribution.toml) 维护仓库身份、命令分组和用途，版本来自源码 |
| 私有审核目录 | 两端原件的来源、`review.json`、签名后文件的摘要、WinGet 待审清单。内部候选含应用源码，不能直接公开 |
| 公开分发仓库 `arooky/xutils-releases` | 首页、安装说明、手册、Schema、许可、Scoop bucket 和当版文件登记。GitHub 自动打包的源码仅含这个分发仓库 |
| 同一条正式 Release | 两个完整便携包与一份 `SHA256SUMS` 是三个主入口。另附每个命令的 Windows ZIP 和 Linux tar.gz、Scoop 套装依赖包、含下载页和已签名 APT 源的 `apt-amd64.tar` 快照。共 65 个附件 |
| GitHub Pages | 静态下载页和 APT 源。手册指向该版分发标签，单品链接直达该版 Release。软件包索引仅列当前 30 个单品和元包，文件池另保留上一版被替换的包，最多 62 个。更早版本可从对应发行快照取得 |

套件日期 `YYYY.M.D` 不补零，必须晚于上一版。标签 `xutils-v<日期>` 只在公开分发仓库正式发布时创建。每个工具单独计版本。同一版本的 Windows、Linux 和 DEB 三个原件一同复用，不能以同名文件替换不同内容。若程序、依赖、许可或单品包内说明的变化需要交付，先评估并递增相应工具版本。相同版本的共享 DLL 冲突、缺件或摘要错误都要阻止混装。

更改 GitHub 账号或仓库名称时，重新核对仓库和所有者编号、下载地址、Scoop bucket 与 APT 源。已安装的用户需要迁移源地址，升级说明中要写明旧地址、新地址及核验办法。公钥轮换另行安排。

## 准备一次发行

GitHub Release 正文直接使用[首版简介](../distribution/changes.md)或 `docs/distribution/updates/<套件日期>.md` 中的当版变化和迁移建议。附件由 GitHub 的 Assets 区域展示，安装与渠道说明留在首页和安装指南。需要调整文案时，在构建候选前完成。

### 取得候选

只有明确授权后才在私仓 master [手动构建候选](ci.md#获取手动候选)。在与候选提交一致的干净主干上，设置仅限私仓的只读 `XUTILS_ACTIONS_TOKEN`。从成功运行的摘要取得编号 `run_id` 和内部 `SHA256SUMS` 文件的 SHA256 `sums_sha256`。以下 Bash 示例中的 `candidate` 和 `preview` 分别指向两个新目录，放在 `dist/` 下或仓库外。

```bash
python3 -B scripts/candidate.py --run "${run_id:?}" --sha256 "${sums_sha256:?}" --out "${candidate:?}"
```

脚本核对私仓身份、工作流、运行结果、有效期、提交和内外层摘要。保留整个候选目录。后续的 `--portable` 指向里面的 `portable/`，它的上一级还应有 `portable-win-x64.zip` 和 `portable-linux-x64.zip` 两份外层原件，正式签名前要逐字节核对。

### 本机预览与正式签名

已有两份内部 ZIP 和校验清单时，首版普通预览可离线完成，也可从[开发入口](../development/mise.md)调用。把套件日期赋给 `suite_date`。后续版本须追加 `--registry-sha256` 和上次发布时核准的登记摘要，此时会联网读取并验证上一版登记和要复用的文件。

```bash
python3 -B scripts/delivery.py preview --portable "${candidate:?}/portable" \
  --out "${preview:?}" --date "${suite_date:?}" --sha256 "${sums_sha256:?}"
```

普通预览仅使用临时测试密钥。打开 `预览.html`，逐项查看下载页、`repo/README.md`、`repo/INSTALL.md`、`RELEASE.md` 和实际附件。预览和正式签名都会检查开发机路径，复用后还会复查程序、重链材料和保留的 DEB。命中时停止并重新准备原件。

正式签名仅在获准的受控 Linux 环境执行。使用权限为 0700 的专用 `GNUPGHOME` 和独立核对的完整 `XUTILS_APT_FINGERPRINT`。沿用相同的候选、日期和登记摘要，换新的 `--out` 目录并追加 `--production --run <编号>`。此时仍需只读 `XUTILS_ACTIONS_TOKEN` 和网络，脚本会复查运行状态、工件有效期与本地原件，拒绝跨提交的原始候选。签名只产生待审文件。

在 Linux 或 WSL 使用 Python 3.12+ 运行 `python3 -B scripts/publish.py check --stage <审核目录> --sha256 <review_sha256>`。从制作端独立取得审核摘要。此命令离线核对完整清单、站点快照、Scoop、APT 主指纹、两份签名、索引和实际 DEB。正式签名后对最终材料再做隔离安装。

### 隔离验证

- Windows 使用 `pwsh -NoProfile -File scripts/tests/scoop-lifecycle.ps1 -Stage <本版目录> -PreviousStage <含较低版本的目录>`。只使用本机可信 Scoop 副本和已核验的 Hashx 旧件。核对真实升级、30 个入口、卸载时保留指定工具和错误摘要拒绝。
- 在 Ubuntu 普通用户下设置已核准的 `XUTILS_APT_FINGERPRINT`，运行 `bash scripts/tests/apt-lifecycle.sh <本版Linux便携包解压目录> <审核目录>/site --previous-payload <含旧版Recentx与Waitx的解压目录>`。使用断网命名空间和临时安装根。旧元包仅模拟依赖。无旧件时可省略最后一组选项，此时只验证合成升级，不能当作真实跨版证据。
- 分别解压两端的整套包，按包内的 [Windows 说明](../distribution/portable-win-x64.md)和 [Ubuntu 说明](../distribution/portable-linux-x64.md)实际运行示例。再从单品解压目录直接运行该工具，检查程序、依赖、许可和重链材料，避免误用 PATH 上的旧版。
- 首次公开前向用户展示实际首页、安装和更新步骤、发行说明、附件及最终摘要，取得批准。在此之前不创建远端仓库、不上传、不部署、不向社区提交。校验和只能确认文件是否匹配，发布者身份需独立核实。

## 审核与正式发布

取得授权后，在公开仓库 main 的 `.github/workflows/pages.yml` 放置[站点工作流模板](../distribution/pages.yml.in)，将 `@REPO@` 替换为公开仓库名。Pages 使用 GitHub Actions 并限制 main 部署。设置目标仓库数字编号 `XUTILS_RELEASE_ID` 和完整签名指纹。使用只限该仓库的 `XUTILS_RELEASE_TOKEN`，上传与分发库提交需 Contents 写权限，请求部署另需 Actions 写权限。勿使用私仓令牌。

以下动作均调用 [publish.py](../../scripts/publish.py)，沿用同一份 `--stage`、`--sha256` 和 `--approved arooky/xutils-releases@<日期>`。从第二步开始传入 `--release-id <草稿编号>`，这个编号和仓库编号不同。

| 动作 | 成功条件及中断恢复 |
| --- | --- |
| `draft` | 在指定仓库按标签查找或创建唯一草稿。先传校验清单，重试仅补缺件。此步不更新 main、不部署。遇到同名不同摘要、未完成的占位文件或其他草稿时停止人工核实 |
| `finish` | 核对附件后，将首页、手册和本版登记一次快进写入分发库，正式发布这份草稿并核对标签。若写入后失去回执，原命令会核实已完成部分再续接。保留返回的登记摘要，供下一版使用 |
| `scoop` | 在确认最新正式版后更新 bucket。已匹配时不重复提交 |
| `site` | 先核对在线文件。缺失或有差异时只请求部署本版的签名快照。已存在未完成运行时不重复请求。派发前复核主干、模板和最新发行，审批后部署前再次确认最新版本和快照摘要 |
| `verify` | 只读回验正式附件、标签与发行目标提交、Scoop 和在线站点。某一渠道失败只恢复该渠道，不能覆盖正式附件或移动标签 |

Scoop 和站点可分别恢复。核对完成后再宣布渠道可用。WinGet 首发只保留本地清单，按实际需求另行选择工具和申请社区审核。保留失败记录，未执行或未通过的检查不得记为成功。
