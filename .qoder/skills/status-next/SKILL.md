---
name: status-next
description: 仅在点名 status-next 时核实 xutils 的进度、工作树残留或本地版本。
---

# 核实工程状态

只核对明确询问的工程事实。一般的只读请求、文档审阅和对话分析不触发此技能。

- 进度查 `git --no-optional-locks status -sb`、相关路径的提交和已有测试结果，区分已提交和未提交的工作。
- 残留查 `git worktree list --porcelain`，按[开发与合入](../../../docs/workflow/README.md#核对工作树与残留)比对登记、磁盘目录、分支和合入情况。识别链接和重解析点，不跟随。
- 版本查源码、本地标签和已有的发行清单。区分计划版本、实际产物与已验证结果。

说明结论和依据，标出无法核实的部分。
