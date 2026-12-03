# 版本、交付索引与安装快照

F11 当前交付归档补证见 交付来源说明：30 工具、60 份双平台归档已建立来源绑定并分别实跑；Emptyx/Exitx 为本轮明确的新补建，原标签、历史实物和 F09 缺口快照保留。下文“2026-11-28快照结果”是 **F09 当时结果**，不能用它覆盖 F11 新证据，也不能把新归档补证理解为已替换本机安装。

源码状态回答“这个Git提交中的工具应报什么版本”；交付基线的当前表回答“该版本对应哪个本地附注标签与集成提交”；安装快照回答“这次在这个平台的外部PATH找到什么文件”。三者不能互相替代。产品实际构建SHA可能早于接受提交和产品合并提交，必须使用原归档中的来源绑定。相同版本不等于同一个文件，缺PATH也不等于工具未实现。本地标签不证明远端Release。

## 可重复检查

在仓库根运行，输出使用新文件名，脚本拒绝覆盖原结果：

```powershell
python scripts/version-index.py --repo . --ref HEAD --output <唯一目录>/repository.json
python scripts/version-index.py --repo . --ref HEAD --scope source --output <唯一目录>/source.json
python scripts/tests/version-index.Tests.py
pwsh -NoProfile -File scripts/tests/agent-workflow.Tests.ps1
python scripts/installed-status.py --inventory <唯一目录>/repository.json --archives <已审核归档清单.json> --git-dir <Git-common-dir> --output <唯一目录>/installed.json
```

`version-index.py`读取同一Git提交中的源码、设计、README和baseline当前表，恰好检查30工具。Inspect仍是只读事实采集、正常退出0，问题列在issues中；版本门禁由新脚本在任何问题时退出1，不改变既有Claim/Update/Integrate机械契约。设计只取头部元数据中的当前版本，状态/目标矛盾会失败；历史演进版本不参与比较。README工具行必须唯一。标签必须存在、为附注、已合入master，且目标提交的有效构建版本一致；标签不能挂在任意已合入旧版本提交上。

默认 `--scope full` 保持上述完整索引语义。日常 CI 显式使用 `--scope source`：仍实读当前提交的全部 30 工具，检查有效构建版本、CMake 版本宏注入、JSON/备用声明、设计与 README 一致性，任何源码问题返回 1；候选尚无产品 tag 不使该范围失败。两种范围共用 Inspect 的同一解析模型；Inspect 在标签检查前保存结构化 `sourceIssues`，source 不按错误文本筛选，也不复制另一套版本解析。

.NET 当前 12 工具以各项目 `Version` 为单源，Inspect 静态核实 csproj 显式启用、已知 targets 生成和 `JsonOut.ToolVersion` 的 const 引用关系；报告中的 `derivation=build-constant`、`derivedFrom`、`generator` 与 `verified` 说明派生来源，`version-index.py` 在 `buildConstantSources` 汇总。缺生成器/编译关联、错误模板、重复项目版本或遗留独立字面量仍报问题。历史提交继续按旧 JSON 常量格式解析，原漂移负例不放宽；静态核对不等于执行任意 MSBuild 或证明原生产品验收。

source 报告显式写 `scope=source`、`certificationScope=source-consistency-only`、`fullIndexCertified=false`、`productDeliveryCertified=false`，`checks.localTagsAndMaster` / `deliveryBaseline` 为 false；checks 表示参与本次结论的范围，`observedFullIndexIssues` 只是 Inspect 观察，不构成该范围认证。源码范围不允许 `--render-baseline`。CI 的私有 checkout 仅在缺少本地 master 引用时，从已 fetch 的真实 `origin/master` 建立本地引用供同源 Inspect 使用；[checkout v4 官方说明](https://github.com/actions/checkout/tree/v4)明确 `fetch-depth: 0` 恢复所有分支与标签历史。不创建产品 tag、不推送、不伪造远端引用。完整索引、安装来源与正式发布仍按各自完整契约核验。

回归使用独立临时Git仓库验证版本漂移、缺字段、解析失败、设计冲突、README重复、缺失/轻量/未合入/错版本标签，保留有效负例。新增范围用例要求无 tag 时 source 通过而默认 full 失败、错误备用版本使两种范围都失败，README 漂移仍被 source 拒绝。安装分类测试使用模拟响应或纯文件，不执行测试伪目标。既有workflow完整回归仍须双平台通过。

## 外部PATH与归档实物

`installed-status.py`只枚举绝对且非空的PATH条目，Windows仅找`.exe`、Linux仅找可执行文件，且只执行冻结的30个xutils名称与本平台PE/ELF文件。空/相对PATH、当前目录、函数、别名、脚本与其它PATHEXT不在此探测范围；另以宿主`Get-Command -All <工具名>`或WSL shell的`command -v <工具名>`核对实际解析。不能把外部PATH命中直接写成用户交互shell必然命中。

对已识别工具仅执行`--version`；归档额外执行`--help`及仓库冻结的安全JSON例（正常只读或无副作用的参数/输入错误envelope）。每次调用超时10秒、stdin关闭、独立捕获stdout/stderr、原始字节base64、退出码；Windows无控制台启动，避免旧工具修改宿主代码页。文件探测前后SHA256必须相同。Linux归档若缺执行位，只在任务临时目录创建同字节副本并赋予执行位，记录原路径、副本路径及两者哈希，不修改原归档。不改PATH、不替换安装，不运行外部任意命令，不重新构建30产品。

归档输入是明确挑选的JSON数组，每项字段为`tool`、`platform`（windows/linux）、`version`、`path`、`sha256`、`sourceCommit`（实际构建SHA，未知为空）、`evidencePaths`。只能填已识别的真实xutils实物，不能把未知程序当测试目标。原始清单与本次结果保存在本批运行目录，不将本机绝对路径作为通用安装地址。

来源确认要求原始JSON证据中**同一工件结构**绑定路径、文件SHA256与实际构建SHA；不能将不同记录中的hash和commit拼在一起。还必须在Git中核实buildSHA存在、为该产品标签祖先、其实际版本源等于归档声明版本；非祖先/缺结构化绑定/缺Git对象时保持来源未证。历史等价声明仍可供人工复核，采集器不把任意文字解释为自动来源确认。保留证据文件自身哈希。源绑定与本平台同文件版本/帮助/JSON身份核验分别记录；本轮身份核验不等于完整产品功能重验。

安装的`version-drift`/`matches-source-version`只比较版本；`archive-match`表示文件SHA256匹配有来源证据且身份检查通过的指定归档，`archive-mismatch`表示与本次指定的有证归档不同（不证明损坏或恶意），`insufficient-evidence`表示尚无可比的有证归档。即使同版本，后两类都仍是未知安装来源。`not-on-external-path`不推断磁盘没有其它安装。超时、格式错误、读取失败和文件变化单列，不伪称正常缺失。
