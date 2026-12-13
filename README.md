# xutils

30 个可独立运行的命令行工具，用于路径与文件、文本与配置、进程与网络、命令执行和 Git 查询。每个工具各有一个命令，无需统一的 `xutils` 启动器；可直接在终端使用，也可通过 JSON 与退出码接入脚本。

## 开始使用

从 [安装与更新](docs/user/install.md) 了解 Windows 的 Scoop 和 Ubuntu 的 APT。可以选一个、多个或全部工具。首次公开前，软件源和下载地址仅用于预览。

独立工具保留各自的版本号。一次套件发行只有一条记录，提供 Windows ZIP、Linux tar.gz 和校验文件。源码开发和私有预览见[开发入口](docs/development/mise.md)与[发行说明](docs/workflow/distribution.md)。

1. [按任务找工具](docs/user/tasks.md)：从“哪个命令会被执行”“文件有什么变化”等问题选择工具。
2. [安装 xutils](docs/user/install.md)：区分源码与可运行包，校验后安装，了解软件源和 PATH 排错。
3. [首次运行与结果说明](docs/user/README.md)：查看帮助、尝试只读命令，理解输出与退出码。
4. [用户变更记录](CHANGELOG.md)：按工具查看当前已交付版本的变化、兼容影响与升级注意。

安装整套工具后，可从[组合示例](docs/user/README.md#第一次运行)开始。遇到旧版本、命令找不到或中文乱码，见[排错步骤](docs/user/install.md#排错)。

## 命令

| 命令 | 说明 |
|---|---|
| diffline | [命令参考](docs/tools/diffline.md) |
| dnsx | [命令参考](docs/tools/dnsx.md) |
| driftx | [命令参考](docs/tools/driftx.md) |
| emptyx | [命令参考](docs/tools/emptyx.md) |
| encx | [命令参考](docs/tools/encx.md) |
| envx | [命令参考](docs/tools/envx.md) |
| exitx | [命令参考](docs/tools/exitx.md) |
| gitrecent | [命令参考](docs/tools/gitrecent.md) |
| gitwhy | [命令参考](docs/tools/gitwhy.md) |
| hashx | [命令参考](docs/tools/hashx.md) |
| headx | [命令参考](docs/tools/headx.md) |
| jsoncheck | [命令参考](docs/tools/jsoncheck.md) |
| kvx | [命令参考](docs/tools/kvx.md) |
| linex | [命令参考](docs/tools/linex.md) |
| logx | [命令参考](docs/tools/logx.md) |
| newerx | [命令参考](docs/tools/newerx.md) |
| ownx | [命令参考](docs/tools/ownx.md) |
| pathx | [命令参考](docs/tools/pathx.md) |
| pidofx | [命令参考](docs/tools/pidofx.md) |
| portcheck | [命令参考](docs/tools/portcheck.md) |
| proctree | [命令参考](docs/tools/proctree.md) |
| recentx | [命令参考](docs/tools/recentx.md) |
| retryx | [命令参考](docs/tools/retryx.md) |
| runx | [命令参考](docs/tools/runx.md) |
| sizex | [命令参考](docs/tools/sizex.md) |
| timex | [命令参考](docs/tools/timex.md) |
| urlx | [命令参考](docs/tools/urlx.md) |
| waitx | [命令参考](docs/tools/waitx.md) |
| watchfile | [命令参考](docs/tools/watchfile.md) |
| whichx | [命令参考](docs/tools/whichx.md) |

## 开发

构建与测试见[开发指南](docs/development/README.md)。
