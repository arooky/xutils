# 命令参考

| 用途 | 命令 | 功能 |
| --- | --- | --- |
| 文件与目录 | [recentx](tools/recentx.md) | 找最近改动的文件 |
|  | [sizex](tools/sizex.md) | 统计大小和磁盘占用 |
|  | [emptyx](tools/emptyx.md) | 找空目录和空文件 |
|  | [newerx](tools/newerx.md) | 比较修改时间 |
|  | [watchfile](tools/watchfile.md) | 监视文件变化 |
| 文件内容 | [headx](tools/headx.md) | 识别文件格式 |
|  | [hashx](tools/hashx.md) | 校验文件和目录 |
|  | [encx](tools/encx.md) | 检查或转换编码与换行符 |
| 文本与日志 | [diffline](tools/diffline.md) | 比较文本差异 |
|  | [linex](tools/linex.md) | 统计行数和行长 |
|  | [logx](tools/logx.md) | 筛选、跟踪和汇总日志 |
| 配置与环境 | [jsoncheck](tools/jsoncheck.md) | 校验 JSON、按路径取值 |
|  | [kvx](tools/kvx.md) | 读取和比较配置 |
|  | [envx](tools/envx.md) | 查询环境变量 |
|  | [driftx](tools/driftx.md) | 比较环境快照 |
| 路径与程序 | [pathx](tools/pathx.md) | 拆分、转换和比较路径 |
|  | [whichx](tools/whichx.md) | 查找程序并解释命中顺序 |
| 进程 | [ownx](tools/ownx.md) | 查找占用端口或文件的进程 |
|  | [pidofx](tools/pidofx.md) | 按名称查进程号 |
|  | [proctree](tools/proctree.md) | 追溯父子进程 |
| 网络 | [urlx](tools/urlx.md) | 解析和编解码网址 |
|  | [dnsx](tools/dnsx.md) | 查询和比较 DNS 记录 |
|  | [portcheck](tools/portcheck.md) | 检测端口连通性 |
| 运行命令 | [runx](tools/runx.md) | 记录并比较运行结果 |
|  | [timex](tools/timex.md) | 计时 |
|  | [waitx](tools/waitx.md) | 等待条件满足 |
|  | [retryx](tools/retryx.md) | 在失败后重试 |
|  | [exitx](tools/exitx.md) | 解释退出码 |
| Git | [gitrecent](tools/gitrecent.md) | 汇总近期提交 |
|  | [gitwhy](tools/gitwhy.md) | 追溯文件或某行代码的改动 |

## 放进脚本前

结果写入标准输出，诊断信息写入标准错误。`--json` 返回结构化结果。管道末端的退出码不代表每个命令都成功。

退出码 `1` 也可以表示判断为否。例如 `diffline` 发现差异时返回 `1`。其他情况见[退出码约定](../conventions.md#2-退出码)。
