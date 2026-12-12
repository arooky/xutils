# Go 与 C++ 的本地版本核对

在仓库根目录运行 [cli-versions.py](../../scripts/tests/cli-versions.py)。适用于准备好本地提交、尚未打标签的阶段。使用 Python 3、Git 和 PowerShell 7，检查过程不联网，不构建、安装、打标签或更新交付记录。

```sh
python -B scripts/tests/cli-versions.py
python -B scripts/tests/cli-versions.py --tool sizex --tool pidofx
python -B scripts/tests/cli-versions.py --binary sizex=./bin/sizex --binary pidofx=./bin/pidofx
python -B scripts/tests/cli-versions.py --self-test
```

Windows 请显式写出实物路径的 `.exe` 后缀，路径有空格时将整个 `工具=路径` 参数放入引号。只传可信的本地文件。可用 `--repo 路径` 指向另一个本地工作树根目录，实物路径始终相对调用目录解析。默认使用 `pwsh`，也可用 `--pwsh` 指向本机 PowerShell 7。

## 核对范围

- 默认核对 Go 与 C++ 全部产品的源码。可重复指定 `--tool` 以缩小范围。传入 `--binary` 时默认检查这些映射的工具，若同时指定 `--tool`，两边的工具集合必须一致。工具重名、缺少映射或混入其他技术栈都作为用法错误处理。
- 复用 [version-index.py](../../scripts/version-index.py) 的源码范围和 `InspectScope versions` 解析。只采用选中工具的源码阶段诊断、有效构建版本、各处声明、设计头部元数据与 README 当前状态表。索引自身会读取本地 master 与标签信息，因此需要有本地 master 分支。检查不要求标签存在、合入 master 或更新交付基线。从索引取得 HEAD 的提交号后，所有补充声明都从同一提交读取。未提交的工作区修改不在检查范围内。
- Go 检查 `core/report.go` 的唯一工具名与版本常量，以及 `cli/help.go` 中带工具名、版本号的静态 JSON 示例。Sizex 使用 `internal/core` 和 `internal/cli`。C++ 检查 CMake 版本值、向目标实际传入的版本宏、`src/version.hpp` 的工具名和版本宏引用，并核对存在的备用版本定义。按仓库现有声明形式识别，未实现通用 Go、CMake 或 C++ 解析器。遇到新声明形式应先核实再更新检查。
- 仅对显式指定的实物分别执行 `-V`、`--version`，不用 shell 拼接命令，也不在 PATH 寻找产品。每次最多 5 秒，要求退出 0、stderr 为空、stdout 严格为一行 `工具名 版本号`（LF 或 CRLF）。未给实物时报告只说明源码结果。通过只说明上述版本一致，不能证明实物来自所选源码、具备完整功能、已经安装或已经发行。

## 如何读结果

stdout 为一份 JSON，各工具分别记录来源、版本、诊断和已执行的实物检查。退出 0 表示选定检查全部通过，1 表示发现不一致或检查无法完成，2 表示命令参数有误。排查时先看 `issues`，再核对有差异的声明和实际使用的二进制文件。

`--self-test` 在独立临时目录中构造不含标签的本地 Git 夹具，检查一致的声明、版本漂移、失效的宏绑定和错误的版本输出。夹具不依赖已安装的 xutils 工具。实际产品核对需单独指定实物。
