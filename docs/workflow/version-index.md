# 从源码核对版本

在仓库根目录运行。只需要 Python 和 Git，默认读取 HEAD 已提交的内容，工作树中尚未提交的修改不会影响结果。

```powershell
python -B scripts/version-index.py --scope source
python -B scripts/version-index.py --scope full
```

- `source` 核对 30 个工具的构建版本、设计文档头部的版本、C++ 注入宏及备用定义、.NET 项目版本与 JSON 引用的生成常量。Go 读取各工具的 `core/report.go`，其中 Sizex 使用 `internal/core`。浅克隆也可运行，无需本地 master 和标签。
- `full` 是默认范围。它还核对每个 `<tool>-v<版本>` 本地附注标签指向的提交已合入 master，且该提交声明了同一个版本。用于发布前核查或恢复后比对，需要相应的历史和引用。源码仓不分发预览标签，新克隆先用 `source`。完整核对时从受信的本地备份按清单恢复附注标签并核对对象与目标，不从旧远端批量拉取。

用 `--ref` 指定其他提交。结果是 UTF-8 JSON，有问题时退出 1。只看 `issues` 即可定位冲突，`tools` 列出各版本来源。指定 `--output` 时只写新文件，终端显示摘要。工具的主版本声明同时供构建和打包读取。README 排版及历史交付表不参与核对。

## 安装与归档

[版本差异](../development/version-diff.md)可比较源码、平台分发和现有安装快照，无需执行本机工具。若需采集新快照，请先确认 PATH 和归档中的程序可信，再运行以下命令。

```powershell
python -B scripts/version-index.py --output repository.json
python -B scripts/installed-status.py --inventory repository.json --output installed.json
```

`installed-status.py` 从绝对 PATH 条目中查找 30 个工具，仅对本机 PE 或 ELF 执行 `--version`。它会忽略空项、相对路径、别名、函数和脚本。宿主命令解析另用 `Get-Command -All` 或 `command -v` 核对。

要核验实物来源，另传 `--archives` 和 `--git-dir`，按交付来源说明准备归档清单和 Git 公共目录。归档还要实跑帮助和只读 JSON 示例。文件 SHA-256、实际构建提交和原始证据必须能相互印证。同版本的文件仍可能来自不同构建，本地标签也不能证明已发行。
