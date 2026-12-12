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

## 使用提示

先用 inspect 确认键名再用 get 取值。分享结果前检查配置中是否含有秘密。

遇到复杂配置时先确认支持的格式与限制。应用自己的变量替换规则可能与文件中的原文不同。

[完整参数、结果与退出码](../../tools/kvx.md) · [按任务找工具](../tasks.md) · [安装及排错](../install.md)
