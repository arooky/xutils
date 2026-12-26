# 开发与合入

先确认使用者遇到什么问题，用什么输入可以复现，改完后应该看到什么。查对应[设计和示例](../user/tasks.md)，按[开发入口](../development/README.md)构建和[选择测试](../development/testing.md)。新工具先写设计，已有工具的修复、回归和必要说明一起提交。

提交范围与合入要求见[开发规范](../conventions.md#13-开发与合入)。

## 在本地协作

```sh
git status --short --branch
git worktree list --porcelain
git log -5 --oneline
```

工作区干净时可直接在开发分支工作。并行写入有重叠时先划分文件，由一人合并公共部分。确需隔离且分支、路径均未占用时，可用 `git worktree add -b fix/whichx-help .worktrees/whichx-help master`。已有分支经交接后用 `git worktree add <空闲路径> <已有分支>`，保留原提交。

## 核对工作树与残留

对照 `git worktree list --porcelain`、`git branch -vv` 和磁盘目录。确认工作树属于本次任务，检查未合入的改动、未跟踪文件和被忽略的本机产物。仍需保留的日志、报告和交接材料移到仓库外。

快进合入后用 `git merge-base --is-ancestor <分支> master` 核对。压缩合入后，逐项比较原分支的变更和主干实际差异。只清理已确认合入且无人使用的工作树和分支。遇到路径缺失、联接或归属不明的目录时先保留。

## 提交一个可以解释的变化

按[规范 §13](../conventions.md#13-开发与合入)用中文写清对象与效果，例如 `fix(waitx): 避免响应中断时反向等待误触发后续命令`。标题足够时可省略正文。有必要时解释触发条件、原因或迁移影响。

在干净主干用 `git rev-parse HEAD` 取合入前的起点，保存到变量 `base`。按可以独立审阅和撤回的变化选择合入方式。

- 分支上的提交已经完整、可以各自保留且主干没有分叉，用 `git merge --ff-only <分支>`。
- 同一问题经过多次修补、还需联动公共文件或分支已分叉，默认用 `git merge --squash <分支>`。集成人把对应的更新记录、版本预期和公共测试一同暂存，检查 `git diff --cached --check` 和 `git diff --cached`，验收后一次提交。
- 分支含多个独立问题时分别保留。确需保留分支演进或独立的合并决策时，说明保留合并节点的理由及冲突如何解决。不为每个分组额外提交一次合入记录。

按[规范 §6](../conventions.md#6-测试)核对最终差异，主干前进、解决冲突或补充公共改动后按影响补验。以合入前的主干提交为基线，直接在主干开发则用工作开始前的提交号。

```sh
python -B scripts/ci.py commits --base "$base"
git log --reverse --diff-merges=first-parent --format=full -p "$base..HEAD"
```

脚本检查标题格式并提示新增的合并节点。逐条对照说明与补丁，尤其检查相对第一父提交带来的变化。每个问题的实现、测试和文档应能一起撤回。按[实物与原生验收](../development/testing.md#实物与原生验收)私存原件和复用依据，报告提交、平台、结果及缺口。只为实际交付的新产品版本创建附注标签，默认只做本地集成。

## 同步项目仓库

获准推送后，先核对目标仓和分支。用上一次已确认的远端提交作为 `--base` 检查整个新增区间，确认是快进，再用 `git push --no-follow-tags origin master:refs/heads/master` 同步主干。历史替换须单独授权。已有 PR 的更新会触发 PR 检查，开始前确认获准运行。

旧标签指向的历史版本可能含自动发行脚本。不要推送标签或镜像。新检出可用 `git config --local push.followTags false` 关闭自动跟随，并将 [pre-push](../../scripts/git-hooks/pre-push) 安装到本仓 Git 钩子目录，保留执行权限。已有钩子时先检查并合并规则，不覆盖。该钩子只允许推送分支，不能替代远端权限管理。

## 查询版本

新克隆先用 `python -B scripts/version-index.py --scope source` 核对已提交的源码和设计。用 `git log --oneline -- xutils-dotnet/src/Whichx` 查单品演进。具备完整历史、本地 master 和相应附注标签后，再运行 `python -B scripts/version-index.py --scope full`，用 `git show --no-patch whichx-v0.7.3` 查看具体标签。构建产物应另查清单、摘要与实测结果。参见[版本与安装](version-index.md)、[持续集成](ci.md)、[发行与恢复](distribution.md)。
