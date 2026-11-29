# 按任务找工具

先按要解决的问题选择工具，再用该工具的 `-h` 查看日常示例。下列链接是完整设计与命令参考，覆盖输入、输出、边界和退出码；版本统一查[首页索引](../../README.md#工具状态30-个独立工具)或交付基线，不在这里重复维护。

## 路径与文件

- [pathx](../tools/pathx.md)：整理路径、切换路径形式或比较路径；多数命令只做词法处理。
- [whichx](../tools/whichx.md)：知道命令文件在哪里、是否被另一份安装遮蔽。
- [sizex](../tools/sizex.md)：统计文件或目录体积，找出占空间的大文件。
- [emptyx](../tools/emptyx.md)：列出零字节文件和空目录，不删除。首次试用可先按参考文档“准备演示目录”建一个含空文件、空目录和 `build/` 的临时目录，再用 `emptyx --kind file .`、`emptyx --kind dir --exclude build .` 实际寻找空项。
- [recentx](../tools/recentx.md)：找出按文件系统时间最近变化的文件。
- [newerx](../tools/newerx.md)：判断第一个文件或目录是否比第二个更新。
- [hashx](../tools/hashx.md)：用哈希比较内容、生成或核对清单、查找重复文件。
- [headx](../tools/headx.md)：识别文件头类型，查看支持格式的结构摘要。
- [encx](../tools/encx.md)：检查编码、BOM 与换行，或明确执行转换。
- [watchfile](../tools/watchfile.md)：监视已有文件或目录的变化，可触发命令。

## 文本与配置

- [jsoncheck](../tools/jsoncheck.md)：检查 JSON/JSONL 语法、读取节点或只读美化。
- [linex](../tools/linex.md)：统计行数、超长行及文本指标。
- [diffline](../tools/diffline.md)：比较两份文本的行级变化。
- [kvx](../tools/kvx.md)：只读查看、取值或比较简单配置。
- [envx](../tools/envx.md)：查询当前环境变量、配置值或 PATH 条目。
- [logx](../tools/logx.md)：筛选、合并、跟随文本或 JSONL 日志事件。
- [urlx](../tools/urlx.md)：分解与重建 URL、百分号编解码，不联网。

## 进程与网络

- [proctree](../tools/proctree.md)：按父子关系查看当前进程快照。
- [pidofx](../tools/pidofx.md)：按进程名查 PID 和可选进程信息。
- [ownx](../tools/ownx.md)：查询谁占用端口、文件或其他支持的资源，只读。
- [portcheck](../tools/portcheck.md)：探测明确指定的主机和端口是否可达。
- [dnsx](../tools/dnsx.md)：查询 DNS 记录，按需比较解析结果。
- [waitx](../tools/waitx.md)：等待文件、服务或进程条件成立。

## 执行与环境检查

- [runx](../tools/runx.md)：运行一条命令并报告结果，可保存输出与记录。
- [timex](../tools/timex.md)：对命令计时，做多轮统计。
- [retryx](../tools/retryx.md)：对适合重复执行的命令按策略重试。
- [exitx](../tools/exitx.md)：解释退出状态，或运行命令后解释结果。
- [driftx](../tools/driftx.md)：保存选定环境快照、比较差异或检查偏移。

## Git 查询

- [gitrecent](../tools/gitrecent.md)：汇总一段时间或修订范围内的提交、作者与文件变化。
- [gitwhy](../tools/gitwhy.md)：查看某个路径或行是谁在哪个提交中改的。

## 几个容易混淆的选择

文件占多少空间用 sizex，文本有多少行用 linex，空文件或空目录用 emptyx。文件系统最近变化用 recentx，Git 提交活动用 gitrecent，某路径或行的归属用 gitwhy。

命令路径用 whichx；PowerShell 的别名与函数还应使用 `Get-Command` 检查。某个端口能否连接用 portcheck，端口或文件由谁占用用 ownx。URL 字符串处理用 urlx，实际网络探测另选 portcheck、dnsx 或 waitx。

## 一个无需联网的例子

以下 PowerShell 7 示例已在 Windows x64 实跑，只解析字符串：

```powershell
urlx 'https://example.com/docs?q=hello#intro'
```

它会拆出 URL 各部分，不连接示例域名。其他首次运行示例见[使用入口](README.md#第一次运行)。

encx 的转换、driftx 的快照保存会写文件；runx、timex、retryx 和带执行选项的 waitx/watchfile 会执行你指定的命令。使用前按各自帮助确认目标、输出位置及命令能否重复执行。

`treex` 是单独维护的项目，不属于这 30 个工具；若已安装，可用 whichx 查询它的命令路径。
