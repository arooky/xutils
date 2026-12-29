# 用 hashx 核对下载文件和本地副本

有两个文件时，可以直接比较。把 `before.txt` 原样复制为 `copy.txt`，再执行下面的命令。

```sh
hashx compare before.txt copy.txt
```

两份内容相同时显示 `equal`。哪怕只改变换行形式或字节顺序标记，摘要也会变化。要看具体哪一行变了，用 [diffline](diffline.md)。

## 只有一个文件和预期摘要

```sh
hashx before.txt
hashx -q before.txt
```

默认计算 SHA-256，先显示摘要再显示文件名。`-q` 只输出摘要，方便和发布者提供的完整值逐字符核对。

例如，文件恰好包含三个字节 `abc`，没有换行或 BOM，SHA-256 应为

```text
ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad
```

请通过可信渠道取得预期摘要。两个文件的内容相同无法证明来源相同。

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

比较只读取两份 JSON 清单，即使原目录已移走也能运行。输出列出文件的新增、删除、修改、未变数量及目录变化。相同返回 0，有差异返回 1。`-q` 只列差异，`--json` 便于脚本处理。`--renames` 把大小和摘要相同的删除与新增路径放在一组，多份同内容文件不会逐对配对。候选无法证明文件真的改了名。

默认清单 v1 只记文件。使用 `--directories` 会生成含中间目录和空目录的 v2 清单。请用同一格式和算法对比，旧版 v1 可以相互比较。离线比较拒绝混用 v1 与 v2、部分失败的清单或 GNU 校验和文本，返回 3。直接比较现有目录仍用 `hashx diff demo backup`。

`verify` 会读取实际文件，核对摘要和清单中声明的字节数，另检查 v2 记录的目录是否存在。`--strict` 还报告清单外的文件，使用 v2 时也报告清单外的目录。只核对可信清单，必要时用 `--root` 指定已确认的根目录。筛选多余项目时，使用与生成清单相同的 `--exclude`。

严格核对返回 0 才表示全部通过。返回 1 时，可加 `-v` 查看失败原因，包括子目录无法读取或文件大小不符。根目录不存在返回 4，无权列举根目录返回 5。若生成清单时发生错误，请先解决错误再重新生成，核对不完整的 JSON 清单会返回 3。
