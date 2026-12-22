# hashx · 确认文件内容是否一致

在临时目录准备 `before.txt`，把它原样复制为 `copy.txt`。

```sh
hashx before.txt
```

默认使用 SHA-256，先显示摘要，再显示文件名。`hashx -q before.txt` 只输出摘要，适合脚本读取。 核对下载文件时，请从可信渠道取得预期摘要。

## 直接比较两个文件

```sh
hashx compare before.txt copy.txt
```

原样复制时输出 `equal`。修改副本的一行后再比较即可看到差异。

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

## 使用提示

内容相同无法证明来源相同，换行或字节顺序标记改变也会影响摘要。

[完整参数、结果与退出码](../../tools/hashx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
