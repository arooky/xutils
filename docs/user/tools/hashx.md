# 用 hashx 核对下载文件和本地副本

## 用可信清单核对下载

先通过可信渠道取得发布者的 `SHA256SUMS`。检查清单中的文件名和路径，把列出的文件放到对应位置。在下载目录执行

```sh
hashx verify --root . SHA256SUMS
```

`--root .` 让相对路径从当前目录开始查找，不能限制清单里的绝对路径。清单有多项时会逐项核对。每项显示 `OK` 或 `FAILED`，全部通过返回 0。改动一个字节或缺少一项都返回 1，即使其他文件都通过。内容相符只能说明与这份清单一致，无法证明发布者身份。

若要定位失败原因，下面两条命令分别给出详细诊断和结构化结果。

```sh
hashx verify --root . -v SHA256SUMS
hashx verify --root . --json SHA256SUMS
```

`-v` 在标准错误中指出失败文件和原因。脚本可读 `result.files` 中每项的 `path` 与 `status`。`match` 是相符，`mismatch` 是不符，`missing` 是缺失。读取失败时检查 `error`，不要只看第一项。

如果 GNU 校验和行的文件名中夹有 NUL，或 Windows 上的文件名无法按 UTF-8 解码，整份清单返回 3，JSON 的错误码为 `invalid_manifest`，不会给出任何匹配项。请重新取得完整清单，避免删除坏字节后核对了另一个文件。

### 只有一个可信的 SHA-256 值

可将完整摘要、两个空格和文件名写成一行 GNU 格式的 `SHA256SUMS`，再用上面的命令核对。例如 `before.txt` 只有三个字节 `abc`，没有换行或 BOM，对应的清单是

```text
ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad  before.txt
```

## 比较两个本地副本

把 `before.txt` 原样复制为 `copy.txt`，再执行下面的命令。

```sh
hashx compare before.txt copy.txt
```

原样复制时显示 `equal`，返回 0。若只在副本的 `abc` 后加一个 LF 或一组 CRLF，就会显示 `not equal`，返回 1。`hashx compare` 默认按原始字节计算 SHA-256，换行符和字节顺序标记（BOM）都计入摘要。即使内容含有非法 UTF-8 字节，也能核对摘要。

要看哪一行变了，用 [diffline](diffline.md#末尾换行和额外空行)。上述三种写法都只有一行 `abc`，再多一个空行才会报告新增块。

## 只计算文件摘要

```sh
hashx before.txt
hashx -q before.txt
```

默认计算 SHA-256，先显示摘要再显示文件名。`-q` 只输出摘要。自己对下载文件计算得到的值不能替代独立取得的可信清单。

## 根据 NUL 路径清单计算摘要

已有 UTF-8 路径清单 `paths.bin` 时，先确认生成清单的程序成功退出，再从同一工作目录运行。

```sh
hashx hash --files0-from paths.bin --json
```

清单里至少要有一个文件名，每项末尾都要有 NUL。**零字节清单、空项和末项缺 NUL 都会使整批返回 3。** 零字节文件本身可以正常计算摘要，只需把文件名写进清单。若上游成功且没有命中，允许无结果的脚本可跳过这一步。不要先用 `pathx` 重新分隔可能截断的输入，详见[跨工具清单规则](../../development/path-pipes.md)。

## 保存目录结构并比较两次清单

在临时工作目录中准备 `demo` 和它的副本 `backup`。在副本中改名一个文件，再建一个空目录。把两份清单放在被扫描目录之外。

```sh
hashx manifest --directories demo --json > before.json
hashx manifest --directories backup --json > after.json
hashx diff --manifests --renames before.json after.json
hashx verify --root backup --strict after.json
```

每次生成清单后，确认返回 0 再继续。根路径或需要保存的路径含非法 UTF-8 字节时，`manifest --json` 返回 3，错误码为 `invalid_input`。这时重定向得到的文件只含错误报告。请核实文件名并修正编码，或用 `--exclude` 排除确定不需要的子项。文件名中合法的替换字符 U+FFFD 可以正常保存和核对。

比较只读取两份 JSON 清单，即使原目录已移走也能运行。输出列出文件的新增、删除、修改、未变数量及目录变化。相同返回 0，有差异返回 1。`-q` 只列差异，`--json` 便于脚本处理。`--renames` 把大小和摘要相同的删除与新增路径放在一组，多份同内容文件不会逐对配对。候选无法证明文件真的改了名。

默认清单 v1 只记文件。使用 `--directories` 会生成含中间目录和空目录的 v2 清单。请用同一格式和算法对比，旧版 v1 可以相互比较。离线比较拒绝混用 v1 与 v2、部分失败的清单或 GNU 校验和文本，返回 3。直接比较现有目录仍用 `hashx diff demo backup`。

`verify` 会读取实际文件，核对摘要和清单中声明的字节数，另检查 v2 记录的目录是否存在。`--strict` 还报告清单外的文件，使用 v2 时也报告清单外的目录。只核对可信清单，必要时用 `--root` 指定已确认的根目录。筛选多余项目时，使用与生成清单相同的 `--exclude`。

严格核对返回 0 才表示全部通过。返回 1 时，可加 `-v` 查看失败原因，包括子目录无法读取或文件大小不符。根目录不存在返回 4，无权列举根目录返回 5。若生成清单时发生错误，请先解决错误再重新生成，核对不完整的 JSON 清单会返回 3。
