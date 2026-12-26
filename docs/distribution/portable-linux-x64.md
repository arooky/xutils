# xutils（Linux x64）

在终端中进入解压目录。请保留 `bin` 下各程序的执行权限。

```sh
./bin/encx -q README.zh-CN.md
./bin/encx --help
```

要从其他目录运行这些命令，可在当前终端加入 `bin`。

```sh
export PATH="$PWD/bin:$PATH"
```

升级时校验新包，解压到新目录后切换 `PATH`。删除旧目录前，先确认其中没有自己的文件。

## 依赖与许可

`gitrecent` 和 `gitwhy` 依赖 Git。各命令需要的系统库列在 `materials` 下对应工具的 `dependencies.json` 中。

`versions.json` 记录各命令的版本。项目许可见 `LICENSE`，第三方许可和相关材料见 `materials`。
