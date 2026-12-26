# 用 Qoder 开发 xutils

按照[开发指南](../AGENTS.md)定位代码和选择测试。Qoder 从 `.qoder/rules/` 读取通用规则与分栈提示。以下技能仅在明确点名时使用。

| 工程任务 | 可选技能 |
|---|---|
| 核实开发进度、工作树残留或版本状态 | `status-next` |
| 修改工具代码、验证并在本地集成 | `advance-tools` |
| 恢复中断的开发工作并接手遗留修改 | `takeover-tool` |
| 新增独立工具，先对标再写设计 | `new-tool` |
| 审查 CLI 行为、帮助和测试 | `cli-contract-review` |
| 验收构建产物、打包或交付版本 | `release-tool` |

修改项目技能只编辑 `.agents/skills/`。按[项目规范](conventions.md) §15 生成并检查镜像。
