# kvx · 读取配置中的一个键

在 `app.env` 中写入一行 `DB_HOST=localhost`。用示例文件练习，避免展示真实密码。

```sh
kvx get app.env DB_HOST
```

查询 DB_HOST 的值，结果应包含 localhost。

## 核对文件结构

```sh
kvx inspect app.env
```

先看键数 `count`、重复数 `duplicates` 和键名，再核对拼写和格式。

## 对照两份配置，只看键和重复次数

在 `dev.env` 里写两行 `PORT=8000`、`PORT=8001`，在 `prod.env` 里写一行 `PORT=9000`。运行下面任一命令。

```sh
kvx diff --keys-only dev.env prod.env
kvx diff --keys-only --json dev.env prod.env
```

左侧 PORT 出现两次，右侧一次，退出码为 1。删除左侧任意一行后，两份文件的值仍然不同，但键和次数已经相同，退出码为 0。两边同样重复时仍会列出重复项。

JSON 的 `only_left` 表示右边缺少的键，`only_right` 表示左边缺少的键。`duplicates` 列出重复键及两边出现次数，缺失的一边计为 0。加 `-q` 看精简文本时，行首 `-` 表示右边缺少，`+` 表示左边缺少，`~` 表示两边都有但次数不同。

`--keys-only` 写在 `diff` 后面，允许 `-v`，不能与 `--reveal` 同用。仍会检查整份配置是否合法。键名可见，值不会写入报告或解析错误。普通 `diff --json` 会包含变化的原值，分享前请核对命令。

## 使用提示

先用 inspect 确认键名再用 get 取值。分享结果前检查配置中是否含有秘密。

遇到复杂配置时先确认支持的格式与限制。应用自己的变量替换规则可能与文件中的原文不同。

[完整参数、结果与退出码](../../tools/kvx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
