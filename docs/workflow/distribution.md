# xutils 分发

本页前半部分说明当前流程。后半部分保留旧离线包的复验依据，不应用于新安装。

## 谁维护哪些文件

- 私有源码库的 [distribution.toml](../../distribution.toml) 记录源仓库编号、所有者编号和目标仓库。命令分组和一句话说明也在这里维护，工具版本来自各栈源码。私有首页的排版不参与发行。公共下载 URL、Scoop 清单和 APT 索引由脚本生成。GitHub 用户名变化时只需核对身份与目标仓库，已安装用户需按新地址迁移软件源。
- 公共仓库预定为 arooky/xutils-releases。首页、许可证和 bucket 属于公共仓库。Pages 提供版本化单品、校验文件和 APT。GitHub Release 只有两个完整套件与一个 SHA256SUMS。GitHub 自动列出的源代码只对应分发仓库。WinGet 清单留在内部审核目录。
- 版本化下载地址不得以相同版本替换不同内容。修复已发布程序时递增产品版本。套件的年、月、日不补零，每个编号只使用一次。安装入口见[用户手册](../user/install.md)。

## 准备一次发行

1. 只有明确授权后才在私仓 master [手动构建候选](ci.md#获取手动候选)。核对最终状态、运行 ID、提交与校验清单摘要。
2. 本机使用与候选完全一致的干净主干。以只读环境变量 `XUTILS_ACTIONS_TOKEN` 授权 [candidate.py](../../scripts/candidate.py)。用 `python -B scripts/candidate.py --run <编号> --sha256 <摘要> --out <新目录>` 取得两个原始工件和解出的 `portable/`。脚本复核私仓、所有者、主干、工作流、运行、有效期、外层及内层摘要。内部 ZIP 含应用源码，不得直接上传到公开仓库。
3. 先做[本机预览](../development/mise.md)。首发用[首版说明](../distribution/changes.md)。后续在 `docs/distribution/updates/<套件版本>.md` 写此次变化和迁移办法。[下载模板](../distribution/release.md.in)统一生成安装链接。检查仓库首页、用户手册、附件、渠道与[两平台说明](../distribution/)。
4. 仅在受控 Linux 环境下使用专用 `GNUPGHOME` 和已核对的完整 `XUTILS_APT_FINGERPRINT`。在预览命令上追加 `--production --run <编号>`，输出到新的私有位置。脚本先只读复核运行元数据和本地原件，拒绝跨提交或有开发者路径的候选。正式签名不在 Actions 导入，签名只产生待审材料。
5. 首次公开前展示完整内容、安装步骤和最终摘要，取得批准。在此之前不创建公开仓库、不上传、不部署也不向社区提交清单。

## 审核与正式发布

使用 Python 3.12+。在受信环境执行 `publish.py check` 只读核验，`--stage` 指向解压后的 review 目录，`--sha256` 填写受信运行输出的 review_sha256。执行联网步骤前先检查本次增量说明、历史文件、签名指纹、仓库权限及用户确认。预览密钥永远不得用于正式发布。

取得确认后，在公开分发仓库 main 部署[站点工作流模板](../distribution/pages.yml.in)，把 `@REPO@` 替换为配置中的分发仓库名。路径为 `.github/workflows/pages.yml`。Pages 源选择 GitHub Actions，仅允许 main 部署。新仓库不包含私有历史。使用仅限分发仓库且具有 Contents、Actions 读写权限的短期令牌 XUTILS_RELEASE_TOKEN，固定 XUTILS_RELEASE_ID 和 XUTILS_APT_FINGERPRINT。不要传入源仓库令牌。

- `draft` 与 `finish` 均使用同一组 `--stage`、`--sha256`，另传 `--approved 分发仓库名@套件日期`。只接收正式签名的审核件，严禁修改审核件中的标志或指纹绕过检查。
- `draft` 核对目标身份、模板、历史登记与容量，将三个附件和临时 pages-stage.tar 上传到同一个草稿，在主分支快进登记本次审批、签名指纹、草稿和站点摘要，再触发分发库站点工作流。同一时刻只接受一份待发布的审核件。此步骤会让站点对外可见。历史版本化文件按登记的 SHA256 从旧站补入，重用路径但哈希不同会停止。容量不足时停止并重新评估保留政策。
- 核对部署结果后，`finish` 增加 `--draft-id`。它核对在线站点和草稿，删除中转附件，再更新公开首页、安装指南、bucket 和许可证，发布同一草稿。核对标签和附件后登记版本化文件、保存公钥指纹并结束占用。中途失败保留草稿，先核实阶段与文件，不能更改已发行的同版本资产。WinGet 仍须另行审核。
