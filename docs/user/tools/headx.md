# 用 headx 核对文件的实际格式

下载的文件打不开时，先看文件开头的字节。下面用一个包含普通文件的 ZIP 包演示，无需解压。

```sh
headx demo.zip
```

查看 `Kind`。识别为 ZIP 时显示 `zip`。如果文件名以 `.zip` 结尾，结果却是其他格式，请先核对下载来源。命中格式不代表文件完整。

从 0.17.0 起，普通输出和 `-v` 默认不显示开头字节或文本首行。JSON 中 `magic` 和文本的 `text.preview` 默认为 `null`，仍可查看 `kind`、编码等判断依据。文件路径和显式列出的条目名仍可能敏感。

确认可以展示内容后，用 `headx --preview demo.zip` 查看 `Magic`（最多 8 字节）。对文本文件使用 `--preview` 还会显示首行片段。只需要指定数量的字节时用 `--hex N`，不会顺带显示首行。

只需要类型时可以省略其他列。

```console
$ headx -q demo.zip
zip
```

遇到 `unknown` 时，用 `headx --hex 16 demo.zip` 查看开头的 16 个字节。识别出格式后，还要单独验证整个文件是否完整。

## 从 NUL 清单批量识别

在 Bash 中可直接传递含空格或换行的文件名。

```bash
find . -type f -print0 | headx --files0-from - --json
headx --files0-from paths.bin --json
```

第二条读取已有的 `paths.bin`。每个路径按 UTF-8 编码，以一个零字节结束，最后一个也要有。路径相对运行命令时的工作目录，字面 `-` 指名为连字符的文件。只给清单或位置路径其中一种。空文件表示没有目标，空项或截断清单返回 3，整单验证完毕才处理目标。单项失败后仍会继续，请检查每个文件的结果。目录不会递归展开。

每条路径按 UTF-8 原始字节计，最多 96 KiB，不计末尾的 NUL。整份清单最多 100000 项、16 MiB，所有 NUL 都计入总量。超限返回 3，本批不处理。请让上游在完整的 NUL 记录之间拆批，逐批检查退出码。不要按固定字节位置截断路径。

## 查看压缩包内的条目

```sh
headx --entries demo.zip
```

先确认 `Kind` 是 `zip`，再查看识别出的条目，决定需要哪个文件。

列表为空时，可以查看具体原因。

```sh
headx --entries --diagnose demo.zip
headx --entries --diagnose --json demo.zip
```

查看 `result.files[0].zip.diagnostic.status`。`empty` 表示确认目录为空，`complete` 表示已列完目录项。`invalid` 表示读到的目录结构有矛盾，`incomplete` 表示输入不足，`unsupported` 表示遇到不支持的结构。`limited` 会在 `reason` 和 `limit` 中说明触及哪项上限。若标准输入只读到 64 KiB 前缀，可以改传文件路径。识别 ZIP 成功仍返回 0，脚本应另查目录状态。

结构摘要有读取范围限制。核对整个文件的摘要可用 [hashx](hashx.md)。
