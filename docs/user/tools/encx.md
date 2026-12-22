# encx · 排查文本乱码和换行差异

将“你好，世界”保存为 UTF-8 文件 `notes.txt`。下面两次检查都只读。

```sh
encx notes.txt
```

先看 `Encoding`（编码）、`BOM`（字节顺序标记）和 `Newline`（换行形式）。

## 检查是否符合项目要求

```sh
encx --expect-encoding utf-8 notes.txt
```

通过表示符合本次指定的编码要求。

## 从 NUL 清单批量检查

在 Bash 中可直接传递含空格或换行的文件名。

```bash
find . -type f -print0 | encx --files0-from - --json
encx find --files0-from paths.bin --json
```

第二条读取已有的 `paths.bin`。每个路径按 UTF-8 编码，以一个零字节结束，最后一个也要有。路径相对运行命令时的工作目录，字面 `-` 指名为连字符的文件。只给清单或位置路径其中一种。空文件表示没有目标，空项或截断清单返回 3，整单验证完毕才处理目标。单项失败后仍会继续，请检查每个文件的结果。清单只可用于检查和筛选，不能交给 `convert` 或 `newline` 改写。

## 预览有备份的批量改写

在练习目录 `demo` 中放入几个文本副本，先检查把换行改为 LF 的计划。

```sh
encx newline demo --to lf --backup --dry-run
```

若 `a.txt` 和 `a.txt.bak` 同时在批次中，命令返回 3，整批不写入。先把需要保留的旧备份移到扫描范围外。也可以用 `--exclude "*.bak"` 排除递归输入中的备份，但这仍允许改写时覆盖同名旧备份。确认预览结果后再去掉 `--dry-run`。编码转换也适用这条规则。

## 使用提示

默认检查不会改写文件。要转换时先看 `encx convert --help`，用副本和 `--dry-run` 核实源编码。

看到参数错误时，直接用文件名做只读检查。文件名以减号开头或与操作同名时可用 `encx -- 文件名`。用 `encx --help` 查看操作列表。

文本太短或仅有 ASCII 字符时，可能有多种兼容解释。先核实来源再考虑转码，保留原件。

[完整参数、结果与退出码](../../tools/encx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
