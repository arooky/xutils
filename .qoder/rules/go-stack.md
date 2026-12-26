---
trigger: glob
globs: "xutils-go/**"
---

# xutils Go

遵循 [项目规范](../../docs/conventions.md) §5–§6 和 [Go 质量门禁](../../docs/development/go-quality.md)。

- `xutils-go/` 采用单 module。入口在 `cmd/<tool>/`，多数实现在 `internal/<tool>/`。Sizex 的 `internal/{cli,core,output}` 归工具自身，跨工具写出边界在 `internal/cliio/`。
- 优先用 `flag` 或 `pflag` 解析简单选项。核心逻辑独立单测，命令级通过 `os/exec` 实跑产物，`testdata/` 的 golden 覆盖默认与 JSON 输出。
- 源码、依赖、共享测试或夹具、门禁改动使用固定工具链，在 Windows/Linux x64 原生运行全模块 test、vet、适用的 race 和产品及测试可达漏洞检查。交叉编译不能代替平台实测。
- Logx 堆预算仅在 race 下排除，普通测试维持原阈值。模块和包级发现、SKIP、未插桩子程序单列。纯文档只做文档检查。
