# XUtils.Cli 小型公共组件

此目录统一已证明重复的标准流与响应文件底层打开行为，不提供命令框架、JSON模型、解析器或产品版本。

`StandardStreams.Open(configureInput: false)` 返回可释放作用域；`Run` / `RunAsync` 在同步或异步操作期间维持该作用域。默认只替换输出，输入必须显式请求才替换。调用方继续负责自己的CLI错误映射和取消策略。

- stdout/stderr 各自检测系统句柄：Windows真实控制台使用WriteConsoleW，不依赖代码页；其他文本输出使用无BOM UTF-8。
- 重定向输出采用系统顺序 `write`/`WriteFile`，不缓存文件位置，保留子进程继承句柄及 stdout/stderr 合流后的写入顺序；短写只重试未写字节，Unix EINTR 重试，零进展和系统错误显式失败。释放包装不会关闭宿主标准句柄；原Console reader/writer在finally恢复，flush失败也恢复。
- 显式输入模式：Windows真实控制台用ReadConsoleW；管道/文件/Unix按既有无BOM UTF-8字节输入读取。控制台行首Ctrl+Z为EOF，重定向中的Ctrl+Z/NUL/换行按内容保留。不调用SetConsoleCP、SetConsoleOutputCP、SetConsoleMode，不捕获或改写Ctrl+C。
- Unicode writer保持跨Write(char)与主动16KiB分块的代理对，处理部分写入和无进展错误；系统若在代理对中间部分返回则显式失败，不把孤低代理项再次提交；异常不会变为成功/EOF。
- 原始二进制必须继续绕过Console.Out，使用各工具已有字节通道。Runx原始导出及其断管语义不能机械替换成Unicode或文本转码。

已冻结门禁包括真实ReadConsoleOutputW字符观察与正负控制、真实CONIN$键盘事件（关闭回显防假阳性）、EOF/Ctrl+C、混合重定向、UTF-8与raw字节、已关闭管道、句柄/Console恢复，以及Windows/Linux Native AOT合成Probe。屏幕API不能完整反映非BMP字体/glyph；UTF-16调用序列及字节流单独严格验证。

系统API依据：[WriteConsole](https://learn.microsoft.com/en-us/windows/console/writeconsole)、[ReadConsole](https://learn.microsoft.com/en-us/windows/console/readconsole)、[GetConsoleMode](https://learn.microsoft.com/en-us/windows/console/getconsolemode)。WriteConsoleInputW只用于私有测试注入，不进入产品输入实现。

真实普通文件顺序回归（先用 `scripts/tests/prepare-standard-streams-probe.py` 生成并原生发布私有 Probe，再指定本平台实物）：

```text
python scripts/tests/standard-streams-order-contract.py --probe <本平台AOT-Probe> --timex <本平台AOT-Timex> --out <不存在的私有证据目录>
```

`--probe` 和 `--timex` 可分别指定。前者严格检查 stdout/stderr/raw 写入、共用描述、初始非零偏移与 PIPE；后者覆盖子进程原始二进制前缀、独立双流/合流、JSON 后缀、人读非零退出诊断和 verbose 多轮顺序。该脚本不构建、不访问云端，不以合成组件检查替代全部引用产品验收。

## 响应文件底层打开器

`ResponseFileInput.Open(path, invalidFile)` 返回调用方负责释放的只读Stream；非普通文件通过调用方异常工厂保留产品错误类型。打开失败、锁冲突及类型查询失败保持原I/O异常，组件不负责CLI/JSON映射。工厂抛异常时同样释放已打开句柄。

Windows使用原FileShare.Read，通过已打开句柄检查磁盘文件/目录；Unix沿用非阻塞打开，同句柄statx/fstat核定普通文件，合法文件符号链接仍允许，FIFO和设备不被当成文本读取。Unix共享建议锁与 `DOTNET_SYSTEM_IO_DISABLEFILELOCKING` 的原约定保持；它不是强制文件安全沙箱。返回流拥有句柄，成功或失败均不能泄漏。

Gitrecent、Gitwhy、Jsoncheck、Kvx、Newerx、Runx保留自己的薄适配器、解析器、缓存、BOM识别、循环检测与错误呈现。Diffline/Linex的更广路径策略不迁入，Timex的原解析器也不迁入。不增加依赖，不建立命令框架。

回归入口：完整.NET solution测试；`scripts/tests/response-input.Tests.py` 对指定Probe和六工具Native AOT执行进程级边界与旧/新输出差分，参数见 `--help`。Probe模板位于共享测试的 `fixtures/ResponseInputProbe/`，只用于私有验收，不随产品分发。当前专项认证范围是Windows x64和本机Linux x64；保留的macOS/ARM分支未新增实测认证。
