# 用 newerx 判断是否需要重新生成文件

把输入文件放在前面，生成的产物放在后面。先保存 `output.txt`，隔几秒再保存 `input.txt`。

```sh
newerx input.txt output.txt
```

| 结果 | 退出码 | 如何处理 |
| --- | --- | --- |
| `newer first` | 0 | 输入更新时间更晚，可以触发构建 |
| `newer second` | 1 | 产物更新时间更晚 |
| 两边时间相同或相差在容差内 | 1 | 没有证据表明输入更新 |
| Linux 递归检查遇到非 UTF-8 名称 | 3 | 查看提示的目录，核对名称后重新比较 |
| 路径缺失，包括首次构建时产物尚未生成 | 4 | 先确认输入存在、输出位置正确，再决定是否首次构建 |
| 无权读取元数据或枚举递归目录 | 5 | 检查访问权限，不能据此跳过构建 |

交换两条路径再运行 `newerx --json output.txt input.txt`，可以观察第二个文件更新时的结果。若两个文件系统的时间精度不同，可加 `--tolerance 1s`，将相差不超过一秒的时间视为相同。

例如输入恰好晚一秒，`--tolerance 1s` 返回 1。JSON 的 `result.newer` 和 `error.code` 都是 `equal`。若路径缺失，`result` 则为 `null`，错误码为 `not_found`。两种情况下 `ok` 都是 `false`，只看这个字段无法决定是否重建。

## 在构建脚本里处理退出码

下面只打印决定，不运行构建。只有退出码 1 表示比较完成且输入没有更新。其他非零值均应停止，保留工具给出的诊断和退出码。

在 Bash 中用括号将 `exit` 限制在本次判断内。

```bash
(
  if newerx -q input.txt output.txt; then
    echo "触发构建"
  else
    code=$?
    if [ "$code" -eq 1 ]; then
      echo "无需重建"
    else
      echo "检查失败，退出码 $code" >&2
      exit "$code"
    fi
  fi
)
```

在 PowerShell 7 中将下面内容另存为新脚本再运行。脚本自行处理原生命令的退出码，找不到程序时直接停止。

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
newerx -q input.txt output.txt
$code = $LASTEXITCODE
switch ($code) {
    0 { '触发构建' }
    1 { '无需重建' }
    default {
        [Console]::Error.WriteLine("检查失败，退出码 $code")
        exit $code
    }
}
```

## 找出目录树中最新的路径

准备两个已有的目录 `src` 和 `build`，分别运行以下命令。

```sh
newerx src build
newerx --recursive src build
```

第一条只比较两个目录自身。第二条还检查非链接后代，`first_evidence_path` 和 `second_evidence_path` 分别给出两侧最新节点的绝对路径。空目录以自身为准。时间并列时优先选根目录。其余节点按相对路径排序，分隔符统一为 `/`，区分大小写，选择排在最前的一项。

递归扫描仍会遍历整棵树。路径不存在返回 4，无权读取元数据或枚举目录返回 5，这些情况下不会给出部分结果。

Linux 上，如果某个名称无法按 UTF-8 解码，递归检查会停止，返回 3。JSON 中的 `error.code` 为 `invalid_path`，`result` 为 `null`。请检查提示目录中的原始文件名，确认并修正编码后重试。合法名称本身可以包含 `�`（U+FFFD），仅看屏幕上的这个字符无法断定哪个文件需要改名。

## 使用提示

Linux 先进入链接指向的目录再处理 `..`。例如 `jump` 指向 `real/sub` 时，`newerx jump/../input other` 比较 `real/input` 与 `other`。直接指定链接作为比较对象返回 3，末尾加 `/` 也一样。普通文件末尾误加目录分隔符返回 4，删掉分隔符再试。

复制时保留的时间戳可能掩盖内容变化。需要比较内容时请使用 [diffline](diffline.md) 或 [hashx](hashx.md)。

## 用文件传入参数

将参数写入 `args.rsp`，在命令行用 `@args.rsp` 读取。嵌套的文件名也从当前工作目录查找。Unix 先进入链接指向的目录再处理 `..`。

一次命令的响应文件合计最多 8 MiB、65,536 个分词、4,096 次引用。重复引用也计入，超限返回 2。遇到限制时可去掉重复引用、缩短清单或分批运行。
