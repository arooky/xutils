# 本地版本差异与离仓安装验证

## 比较来源

`scripts/version-diff.py` 比较指定平台的源码、分发包和已有安装快照。默认按 `version-index.py` 的 source 范围检查已提交的 HEAD，分发清单取脚本旁该平台的 TSV。仓内两份 TSV 记录 2026-12-12 的历史包，不能据此判断当前渠道能否下载。核对其他批次请指定 `--index` 或 `--bundle`。需要 Python 3.11+，现场读取源码还需 Git。

```sh
python scripts/version-diff.py --platform win-x64 --tool logx --tool driftx
python scripts/version-diff.py --ref HEAD --platform linux-x64 --json
python scripts/version-diff.py --inventory source.json --index linux-x64.tsv --platform linux-x64 --installed installed.json --json
python scripts/version-diff.py --inventory source.json --bundle ./bundle --platform win-x64 --installed windows.json --tool whichx
```

- `--inventory` 与 `--ref` 互斥。前者接受通过检查的完整 `version-index.py` JSON（source 或 full），无需现场 Git。版本索引可用 `python scripts/version-index.py --scope source --ref HEAD --output source.json` 生成。筛选 `--tool` 只缩小比较结果，不放宽索引检查。
- `--index` 指定完整平台 TSV，只对照声明版本，不能证明 ZIP 已取得。互斥的 `--bundle` 使用现有分发校验器核对完整目录及哈希，只取指定平台当前包，排除历史包。它还能比较主程序实物 SHA-256。两种方式都不访问远端。
- `--installed` 只读同平台已有 `installed-status.py` JSON。采集行为会执行 PATH 中的程序，请仅使用来源明确的隔离快照。差异脚本自身不调用安装程序或包内命令，不读取快照指向的路径，不输出路径和探测原文。省略该选项只做源码与分发两方比较。
- 跨提交使用快照时，保留当时的基准提交与探测状态，重新按本次版本比较。快照可能过时，匹配不证明来源可信、已发布或交付通过。

## 如何解读

人读与 JSON 使用同一份结果。`schemaVersion=1` 包含 `sourceCommit`、`platform`、`distribution`（tsv 或 bundle）、`installationSourceCommit`、按名称排序的 `tools`、差异工具数 `differentTools` 和 `ok`。

每行输出名称 `tool` 及 `sourceVersion`、`distributionVersion`、`installedVersion`。原快照状态 `recordedStatus` 为 matches-source-version 或 version-drift 时核实探测回执再采用版本。未要求采集记为 not-requested，缺行记为 missing-record，找不到外部命令、超时或探测期间发生变化等沿用原状态。无有效实测时安装版本、安装程序摘要 `installedSha256` 为 null。`packageSha256` 是 ZIP 摘要，不能与程序摘要比。只有完整分发目录提供 `artifactSha256`。

`differences` 列出所有差异，可能同时有多项。

| 值 | 含义 |
| --- | --- |
| source-missing | 分发包含该工具，所选源码提交中没有它，源码版本为 null |
| distribution-missing | 所选源码提交中有该工具，分发未提供它，分发版本与摘要为 null |
| source-distribution-version | 源码与分发版本不同 |
| source-installation-version | 源码与实测安装版本不同 |
| distribution-installation-version | 分发与实测安装版本不同 |
| distribution-installation-hash | 分发主程序与实测安装程序摘要不同，包括同版本异物 |
| installation-unavailable | 要求核对安装，但没有可采用的探测结果 |

退出码 0 表示所选比较一致，1 表示有差异或缺安装证据，2 表示参数错误，3 表示源码检查失败或输入无效，4 表示缺少输入文件、分发成员或 Git，5 表示无读取权限，124 表示索引检查超时。错误信息写入 stderr。

## 离仓安装、升级和卸载

在 Windows x64 与 Linux x64 各运行一次。提供两个可信、可执行的本平台 Logx 实物，旧版在前。脚本会运行这些实物，勿传入未知下载件。Windows 需要 PowerShell 7，Linux 需要 Bash 和现行安装器依赖（含 unzip、flock、timeout）。

```sh
python scripts/tests/version-diff.Tests.py
python scripts/tests/offline-lifecycle.py /path/to/old/logx /path/to/new/logx
```

验证脚本只在临时目录制作本地测试清单与 ZIP。程序取实际提供的两版文件，候选包使用占位提交和夹具材料，仅用于验证安装兼容性。原样复制安装器到临时目录，所有安装、升级、卸载都从无仓库的独立工作目录启动，指定本地包、私有安装目录和私有命令目录，不下载、不修改用户 PATH。覆盖失败升级保留旧文件、旧版可用、成功升级后新版本和实物一致、含外来内容或失去归属时拒绝卸载，以及正常卸载保留相邻文件。安装后、失败升级后、成功升级后都用中英文路径和混合换行日志检查原有 `--level error --json` 筛选结果，以及非法级别的退出码 3 和 `invalid_input`。临时目录运行结束即回收。

这里的双版本试验只验证本地安装流程。正式发布包的来源、许可和全工具覆盖仍由原有打包、下载校验和单工具安装测试负责。
