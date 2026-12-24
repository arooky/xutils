# 可选的项目开发入口

从任意目录执行，示例中的路径换成当前检出目录。需要 Python 3.12+，Linux 可用 `python3`。下面的命令只读检查或打印计划，不安装工具或构建产品。

```powershell
$repo = 'C:\src\xutils'
python -B "$repo/scripts/dev.py" check
python -B "$repo/scripts/dev.py" build whichx --dry-run
python -B "$repo/scripts/dev.py" test retryx --dry-run
```

## 选择使用 mise

阅读 [mise.toml](../../mise.toml) 后，如本机提示项目尚未受信任，可用 `mise trust "$repo/mise.toml"` 单独信任这份配置。该操作会在本机记录信任。已启用 mise 的 PowerShell 可能在进入未受信任的检出目录或启动时显示提示，Git 本身不依赖 mise。跳过 mise 时，直接使用上面的 Python 命令即可，原脚本和成品工具都能独立使用。

```powershell
mise -C "$repo" run check
mise -C "$repo" run build whichx --dry-run
mise -C "$repo" run test retryx --dry-run
```

项目声明 Python 3.13 和 Go 1.27.5，关闭 [自动安装](https://mise.jdx.dev/configuration/settings.html#auto_install)。缺少对应版本时可能使用 PATH 上的程序，`check` 显示实际版本、工具位置和 .NET 固定策略。检查成功表示工具登记和版本策略一致，其他栈缺失仍可单独开发。构建或测试 Go 前另核对实际版本，禁用 Go 自动切换。需要时可显式运行 `mise -C "$repo" install python@3.13 go@1.27.5` 将开发工具下载到 mise 的安装目录，也可自行提供符合要求的版本。无需改系统 PATH、用户级版本配置或 Node.js。

项目变量 `XUTILS_DEV_WORK` 指向当前检出的 `.ci-local/dev`，用于 .NET 私有工具链与 repository 回归证据。直接调用 Python 默认使用同一位置，可在调用进程中指定其他独占目录。多个检出各用各的目录，避免同时向同一目录写入。

## 执行任务

以下参数接在 `python -B "$repo/scripts/dev.py"` 或 `mise -C "$repo" run` 后。相对路径都从仓库根解析，外部材料建议传绝对路径。构建和测试可加 `--dry-run` 先检查命令。

| 参数 | 行为与前提 |
|---|---|
| `build whichx`、`test whichx` | 通过[现有准备脚本](dotnet-toolchain.md)首次下载并校验私有 SDK，后续复用。运行 Release 构建或测试项目，保留 NuGet 审计。正式发布另需 Native AOT |
| `build retryx`、`test retryx` | 依据 [Go 策略](go-quality.md)检查版本，输出到 `xutils-go/dist`，测试指定命令、内部包和共享 cliio |
| `build hashx`、`test hashx` | 需 CMake、Ninja、C++ 编译器及 `VCPKG_ROOT`。使用 default 预设，可恢复依赖。单品构建只选指定目标，测试编译整套辅助程序后按名称筛选 CTest |
| `build-all` | 依次构建 .NET、Go、C++ 开发产物。也可用 `build dotnet`、`build go`、`build cpp` 单独构建一栈 |
| `test dotnet`、`test go`、`test cpp` | 执行对应栈的整套常规测试。单品和整栈测试都会先用 PowerShell 7 重新生成 `samples/fixtures` |
| `test repository` | [仓库回归](testing.md)并复核报告，每次使用新的证据目录 |
| `package --bundle D:/work/bundle --output D:/work/portable` | 从可信完整离线包生成两份 ZIP 和 SHA256SUMS，输出目录须全新 |
| `preview --portable D:/work/portable --out D:/work/preview --date 2026.12.13 --sha256 <摘要>` | 用独立核对过的内部 `SHA256SUMS` 文件 SHA256 生成本地预览。输出目录须全新，需要安装 PowerShell 7、GnuPG 和 Debian 打包工具的 Linux 或 WSL，默认使用临时测试密钥，不上传 |

开发任务遇到子命令失败即停止。修改产品后仍需按改动范围执行双平台门禁，包括 [C++ 专项](cpp-quality.md) 和 [Go 专项](go-quality.md)。本入口的离线契约测试为 `python -B "$repo/scripts/tests/dev.Tests.py"`。
