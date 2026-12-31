# 用 encx 排查乱码和换行差异

把“你好，世界”保存为 UTF-8 文件 `notes.txt`。先检查编码，再决定是否转码。下面的命令都不会改写文件。

```sh
encx notes.txt
encx --expect-encoding utf-8 notes.txt
```

第一条用于诊断。比如将示例保存为不带 BOM、以换行结束的 UTF-8 文件，可以按以下字段判断。

| 字段 | 示例值 | 含义 |
| --- | --- | --- |
| `Encoding` | `UTF-8` | 检测出的编码 |
| `BOM` | `-` | 文件开头没有字节顺序标记 |
| `Newline` | `LF` | 使用单个换行符。Windows 编辑器也可能保存为 `CRLF` |

第二条将编码与预期比较，适合在提交文件前检查。另看 `Basis` 判断依据。纯 ASCII 文件与 UTF-8 兼容，无法确定最初使用了哪种编码。遇到推断结果，转码前先核实来源。

## 两份 CSV 看起来相同，如何安全地统一格式

假设两份文件都显示 `id,name` 和 `1,Alice` 两行，每行都有结束符。先做只读检查。

```sh
encx a.csv b.csv
encx --json a.csv b.csv
```

| 文件 | 编码依据 `encoding_basis` | BOM | 换行 | 可以得出的结论 |
| --- | --- | --- | --- | --- |
| `a.csv` | `ascii` | 无 | LF | 字节兼容 UTF-8 |
| `b.csv` | `bom` | `EF BB BF` | CRLF | 有 UTF-8 标记，换行也不同 |

若要把第二份改成无 BOM 的 UTF-8 和 LF，先把 `b.csv` 复制为新的 `lines.csv`。下面每组第一条都只预览，确认计划后再运行第二条。

```sh
encx newline lines.csv --to lf --backup --dry-run
encx newline lines.csv --to lf --backup
```

现在 `lines.csv` 仍有 UTF-8 BOM，`lines.csv.bak` 保留原始字节。把改完换行的 `lines.csv` 再复制为新的 `clean.csv`，让两步各自保留备份。

```sh
encx convert clean.csv --from utf-8-bom --to utf-8 --backup --dry-run
encx convert clean.csv --from utf-8-bom --to utf-8 --backup
encx --expect-encoding utf-8 --expect-newline lf clean.csv
```

最后一条返回 0 表示格式符合预期。它不检查表格内容是否相同。换行转换也会改动引号内的换行，遇到多行字段请先确认下游要求。若预览发现旧 `.bak`，换一个未用过的副本名再预览。

## 从 NUL 清单批量检查

在 Bash 中可直接传递含空格或换行的文件名。

```bash
find . -type f -print0 | encx --files0-from - --json
encx find --files0-from paths.bin --json
```

第二条读取已有的 `paths.bin`。每个路径按 UTF-8 编码，以一个零字节结束，最后一个也要有。路径相对运行命令时的工作目录，字面 `-` 指名为连字符的文件。只给清单或位置路径其中一种。空文件表示没有目标，空项或截断清单返回 3，整单验证完毕才处理目标。单项失败后仍会继续，请检查每个文件的结果。清单只可用于检查和筛选，不能交给 `convert` 或 `newline` 改写。

每条路径按 UTF-8 原始字节计，最多 96 KiB，不计末尾的 NUL。整份清单最多 100000 项、16 MiB，所有 NUL 都计入总量。超限返回 3，本批不处理。请让上游在完整的 NUL 记录之间拆批，逐批检查退出码。不要按固定字节位置截断路径。

**文件内容和文件名的编码要分开判断。** 在 Linux 上，即使两个文件的内容都是 UTF-8，[文件名也可能含无效字节](recentx.md#给脚本传递路径)。例如 `encx --json src` 分别查出 2 和 4 字节，两个 `path` 却都显示为 `src/x�.txt`。把同一批原始名称传给 `--files0-from` 会因无效 UTF-8 返回 3。不要把 JSON 路径拼成改写参数。先按原始名称核实目标，把文件分别复制为名称明确的副本，再预览改写。

## 预览有备份的批量改写

在练习目录 `demo` 中放入几个文本副本，先检查把换行改为 LF 的计划。

```sh
encx newline demo --to lf --backup --dry-run
```

带 `--backup` 时，`convert` 和 `newline` 都会在改写前把原字节保存到同目录的 `<文件名>.bak`。确认预览结果后再去掉 `--dry-run`。内容未变时不创建备份。

**从 0.14.0 起，`--backup` 不再覆盖旧备份。** 只要 `a.txt.bak` 已存在，即使它是链接、目录，或已用 `--exclude "*.bak"` 排除，预检仍会报告路径并返回 3（`backup_conflict`）。预览与执行相同，整批不写入。把旧备份另存到扫描范围外再预览，也可以在新目录中处理副本。

预览不会预留文件名。若执行中其他进程抢先创建了备份，encx 保留这份备份和对应原件，继续处理其他文件。已完成的改写不会回滚。脚本应检查 `result.files` 的逐项结果。若在预检阶段就发现冲突，`result` 为 `null`。

## 使用提示

默认检查不会改写文件。要转换时先看 `encx convert --help`，用副本和 `--dry-run` 核实源编码。

看到参数错误时，直接用文件名做只读检查。文件名以减号开头或与操作同名时可用 `encx -- 文件名`。用 `encx --help` 查看操作列表。
