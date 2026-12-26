---
trigger: glob
globs: "xutils-cpp/**"
---

# xutils C++

遵循 [项目规范](../../docs/conventions.md) §5–§7、§10 和 [C++ 质量门禁](../../docs/development/cpp-quality.md)。

- `xutils-cpp/` 使用 CMake 与 vcpkg，入口在 `apps/<tool>/`，测试在 `tests/`。`libs/` 包含 Windows 控制台代码页作用域保护。CLI11 解析命令，核心用 doctest 或 Catch2 单测，命令级 golden 覆盖双轨。
- 源码、依赖、测试和构建改动在 Windows/Linux x64 做严格告警的普通 Debug、Release 构建和完整 CTest。Linux 加跑 ASan+UBSan，覆盖项目库、CLI、测试及助手，并做正负对照。
- 发布冒烟与资源预算只用普通 Release。独立程序的完整分发包须附实际依赖的动态库、许可、必要源码和重链材料。
