# xutils

30 个可独立运行的命令行工具，用于路径与文件、文本与配置、进程与网络、命令执行和 Git 查询。每个工具各有一个命令，无需统一的 `xutils` 启动器；可直接在终端使用，也可通过 JSON 与退出码接入脚本。

## 开始使用

优先[单独安装一个命令](docs/user/install.md#单独安装一个命令)。[Windows x64](https://github.com/arooky/xutils/releases/tag/win-x64-20261212) 和 [Linux x64](https://github.com/arooky/xutils/releases/tag/linux-x64-20261212) 分开发行，每个工具有自己的 ZIP、版本和依赖。也可以使用 [PowerShell 脚本](scripts/install.ps1) 或 [Bash 脚本](scripts/install.sh) 安装、更新和卸载指定工具。脚本同目录的平台清单决定实际下载的版本。

在 [GitHub Releases](https://github.com/arooky/xutils/releases) 选择 `xutils-v` 开头的套件版本。Windows x64 下载 `xutils-portable-win-x64.zip`，Linux x64 下载 `xutils-portable-linux-x64.zip`。用同一版本的 `SHA256SUMS` 核对文件，完整解压后从 `bin` 运行。每份套件包含 30 个独立命令。运行库和使用示例见[便携包说明](docs/user/install.md#便携包)。

1. [按任务找工具](docs/user/tasks.md)：从“哪个命令会被执行”“文件有什么变化”等问题选择工具。
2. [获得、安装与更新](docs/user/install.md)：区分源码与可运行包，校验后安装，了解回退和 PATH 排错。
3. [首次运行与结果说明](docs/user/README.md)：查看帮助、尝试只读命令，理解输出与退出码。
4. [用户变更记录](CHANGELOG.md)：按工具查看当前已交付版本的变化、兼容影响与升级注意。

首次使用可以从 `whichx -h` 开始。遇到旧版本、命令找不到或中文乱码，见[排错步骤](docs/user/install.md#排错)。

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
