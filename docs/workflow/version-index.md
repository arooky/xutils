# 从源码核对版本

在仓库根目录运行。只需要 Python 和 Git，默认读取 HEAD 已提交的内容，工作树中尚未提交的修改不会影响结果。

```powershell
python -B scripts/version-index.py --scope source
python -B scripts/version-index.py --scope full
```

- `source` 核对 30 个工具的构建版本、设计文档头部的版本、C++ 注入宏及备用定义、.NET 项目版本与 JSON 引用的生成常量。Go 读取各工具的 `core/report.go`，其中 Sizex 使用 `internal/core`；支持独立或分组的字符串常量声明，忽略注释，拒绝重复声明和未支持的计算表达式，不把表达式中的字符串前缀当成完整版本。浅克隆也可运行，无需本地 master 和标签。
- `full` 是默认范围。它还核对每个 `<tool>-v<版本>` 本地附注标签指向的提交已合入 master，且该提交声明了同一个版本。用于发布前核查或恢复后比对，需要相应的历史和引用。源码仓不分发预览标签，新克隆先用 `source`。完整核对时从受信的本地备份按清单恢复附注标签并核对对象与目标，不从旧远端批量拉取。

用 `--ref` 指定其他提交。结果是 UTF-8 JSON，有问题时退出 1。只看 `issues` 即可定位冲突，`tools` 列出各版本来源。指定 `--output` 时只写新文件，终端显示摘要。工具的主版本声明同时供构建和打包读取。设计头部只读取明确的版本、版本目标或带版本号的状态字段，也支持“当前版本目标”；历史版本说明和“设计中”等文字状态不作为版本。冲突或无效的版本声明仍拒绝。README 排版及历史交付表不参与核对。

## 安装与归档

[版本差异](../development/version-diff.md)可直接比较已有快照。采集新快照会运行本机程序，先确认 PATH 和所选归档可信。快照含本机路径和程序输出，请私存。下例在 Git 忽略的 `.ci-local/` 下分轮保存。目录已使用时，把该组示例中的 `01` 统一换成新编号。两个脚本都会创建输出文件的父目录，拒绝覆盖已有文件。索引即使检查失败也可能写出文件，只有退出 0 且 `ok=true` 时才继续。

### 查本机安装版本

新克隆无需标签。在仓库根目录用 PowerShell 运行。

```powershell
python -B scripts/version-index.py --scope source --output .ci-local/install-01/source.json
if ($LASTEXITCODE -ne 0) { throw '源码索引失败' }
python -B scripts/installed-status.py --inventory .ci-local/install-01/source.json --output .ci-local/install-01/installed.json
```

`installed-status.py` 从非空的绝对 PATH 条目中找程序，不解析别名和函数。只检查第一个匹配文件的文件头，Windows 要求以 `MZ` 开头，Linux 要求 ELF 标记。符合条件才执行 `--version`，遇到脚本会跳过该工具，不继续向后查找。用 `Get-Command -All <工具>` 或 `command -v <工具>` 另查实际 Shell 解析。

### 核实安装文件的来源

使用与构建记录对应的仓库历史、标签和原件。先生成完整索引，同时创建本轮目录。

```powershell
python -B scripts/version-index.py --scope full --output .ci-local/archive-01/repository.json
if ($LASTEXITCODE -ne 0) { throw '完整索引失败' }
```

按下面的结构准备 `.ci-local/archive-01/archives.json`。替换路径、版本和摘要，平台取 `windows` 或 `linux`。归档程序探测在临时工作目录中执行，`path` 请用绝对路径。构建提交未知时填空字符串，不能用标签目标或后补文档的提交代填。

```json
[
  {
    "tool": "whichx",
    "platform": "windows",
    "version": "0.7.3",
    "path": "D:/archive/whichx.exe",
    "sha256": "<实物的 64 位小写十六进制 SHA-256>",
    "sourceCommit": "<实际构建的 40 位小写提交号>",
    "evidencePaths": ["D:/archive/build.json"]
  }
]
```

`evidencePaths` 指向构建时保留的原始记录。下面是脚本能识别的一种结构。外层 `buildSha` 对应清单的 `sourceCommit`，同一条工件记录的文件名和 SHA-256 必须同时匹配。仅有便携包 `versions.json` 的 `sourceCommit` 和 `artifactSha256` 不能通过这项检查。没有原件时填 `"evidencePaths": []`，保留来源未证的结果，不要照样例补造记录。

```json
{
  "buildSha": "<实际构建提交号>",
  "artifacts": [
    {"path": "bin/whichx.exe", "sha256": "<同一实物的 SHA-256>"}
  ]
}
```

```powershell
$commonDir = git rev-parse --path-format=absolute --git-common-dir
if ($LASTEXITCODE -ne 0) { throw '未取得 Git 公共目录' }
python -B scripts/installed-status.py --inventory .ci-local/archive-01/repository.json --archives .ci-local/archive-01/archives.json --git-dir $commonDir --output .ci-local/archive-01/verified.json
```

脚本先核对文件摘要。原始 JSON 必须把同一工件的文件名、SHA-256 和实际构建提交关联起来，不能从无关记录拼接。构建 SHA 必须直接指向 commit 对象，附注标签对象不能代替；该提交须为标签目标本身或其祖先，且当时源码的有效版本声明相符，注释中的旧版本不参与判断。原仓的构建提交要在原仓核实。

对本平台归档还会运行版本、帮助和只读 JSON 探针，核对探测前后的文件摘要。归档审核和离仓消费都要求 `--help` 退出 0，且标准输出至少含一个非空白字符。JSON 同时核对工具名、版本、退出码、`ok` 和错误结构。正常查询须成功，固定错误输入须返回预期错误码。归档每次探测限时 10 秒，身份通过只说明这些探针符合预期。

### 判读结果

| 字段 | 能确认什么 |
|---|---|
| `status` 为 `matches-source-version` 或 `version-drift` | 安装程序报出的版本与源码相同或不同。版本相同仍需查来源 |
| `not-on-external-path` | 指定搜索范围未命中。磁盘其他位置仍可能有安装 |
| `provenance` 为 `archive-match` | 安装文件与指定的有证归档 SHA-256 相同 |
| `archive-mismatch` 或 `insufficient-evidence` | 前者与指定的有证归档不同，后者缺可比原件。两者均不能确认安装来源，也不足以断定文件损坏 |
| 归档 `identity-verified-source-unproven` | 版本、帮助和 JSON 身份已核对，查 `sourceIssues`、`structuredBinding` 与 `sourceGit` 补证 |

退出 0 仍可能有版本漂移、PATH 未命中、缺归档或来源未证。逐项查看 `tools` 和 `archives`。探测超时、无效版本响应、探测期间文件变化或本平台归档身份失败会导致非零退出。完整产品验收和远端发行另查对应记录。
