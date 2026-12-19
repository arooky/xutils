# 使用 xutils

xutils 包含 30 个独立命令，可以按需安装，也可以整套安装。直接调用工具名，无需在前面加 `xutils`。

[按任务找工具](tasks.md) · [Windows 安装](install.md#windows) · [Ubuntu 安装](install.md#ubuntu) · [便携包](install.md#便携包) · [更新与卸载](install.md)

> 首次公开发行前，公开下载和软件源尚未开放。已有离线包时，先按便携包说明核对文件，再把解压目录中的 `bin` 加到当前终端的 `PATH`。

## 第一次运行

在 Bash 或 PowerShell 7.4 及以上版本中，按已安装的工具任选一个例子。下面的命令都可以离线运行，无需准备文件。

```sh
pathx normalize 'draft/../report.csv'
```

[pathx](tools/pathx.md) 将 `draft/..` 这段往返路径消去，输出 `report.csv`。它只整理路径字符串，不会创建或重命名文件。

```sh
exitx 124
```

[exitx](tools/exitx.md) 列出 `124` 的常见含义，例如等待超时。查询本身成功，退出码为 `0`。

## 从一条链接中提取主机名

先看 [urlx](tools/urlx.md) 如何在本机拆分地址。单引号能防止 shell 把 `&` 当作控制符。这个命令不会访问网站。

```sh
urlx --json 'https://example.org/docs?q=hello&lang=zh'
```

在输出的 `result` 对象中找到 `host`。如果只想要主机名，把输出交给 [jsoncheck](tools/jsoncheck.md) 读取这个字段。

```sh
urlx --json 'https://example.org/docs?q=hello&lang=zh' | jsoncheck --get /result/host -
```

结果是 JSON 字符串 `"example.org"`，包含引号。末尾的 `-` 让 `jsoncheck` 从管道读入数据。实际地址中可能有账号或令牌，分享输出前请先核对。

## 放进脚本前

- 用 `--version` 核对实际运行的工具版本，用 `--help` 看参数和示例。有子命令时，可继续查 `pathx normalize -h` 这样的分项帮助。完整内置手册的入口因工具而异，例如 `whichx man`、`pathx man`、`proctree --man`。
- 用 `--json` 获取结构化结果。诊断信息写入标准错误，解析时请与标准输出分开。多条结果的格式见各工具手册。
- 用 `--no-color` 禁用颜色。工具也会识别 `NO_COLOR` 和非终端输出。需要静默运行或预演时，先看该命令是否支持 `--quiet` 或 `--dry-run`。
- 退出码 `0` 通常表示成功。`1` 的含义取决于命令，例如 [diffline](tools/diffline.md) 用它表示两份文本有差异。常见错误有 `2` 用法错误、`3` 输入无效、`4` 资源不存在、`5` 权限不足和 `124` 超时。其他取值请查对应工具手册和[退出码规范](../conventions.md#2-退出码)。

单条命令结束后，在 Bash 里立即读取 `$?`，在 PowerShell 里读取 `$LASTEXITCODE`。管道最后一条命令成功，上游仍可能失败。Bash 可在管道后立即用 `printf '%s\n' "${PIPESTATUS[@]}"` 依次查看每一段的退出码。

## 常见任务

[路径与文件](tasks.md#路径与文件) · [文本与配置](tasks.md#文本与配置) · [进程与网络](tasks.md#进程与网络) · [执行与环境检查](tasks.md#执行与环境检查) · [Git 查询](tasks.md#git-查询)

遇到找不到命令、版本不符或中文乱码，请看[安装与排错](install.md#排错)。在源码仓库中还可运行[六个跨工具练习](task-chains.md)，需要 Python 3 和 Git。
