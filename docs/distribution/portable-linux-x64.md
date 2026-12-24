# xutils · Linux x64

适用于 x86-64，以下步骤以 Ubuntu 24.04 和 26.04 为例。

先用同一发行版的 `SHA256SUMS` 核对 tar.gz 文件，校验通过后再完整解压到空目录。30 个命令都在 `bin` 目录里，请保留程序的执行权限。

## 在 Bash 中试用

先进入解压后包含本文件的目录，列出 `bin` 中最大的 5 个文件，再查看本说明的编码和换行格式。

```bash
./bin/sizex --top-files 5 ./bin
./bin/encx ./README.zh-CN.md
```

想从其他目录直接输入命令名，可以临时修改当前终端的 PATH。退出当前 Shell 后失效。

```bash
export PATH="$PWD/bin:$PATH"
sizex --help
```

## 更新和卸载

校验新版压缩包后解压到新目录，试用后将 PATH 切换到新的 `bin`。用 `type -a sizex` 查看命令来自哪个目录，运行 `sizex --version` 核对版本。卸载时从 Shell 配置移除自己添加的 PATH 项，再删除对应的解压目录。

## 依赖与许可

`gitrecent` 和 `gitwhy` 需要 Git。工具版本见 `versions.json`，项目许可见 `LICENSE`，第三方许可和系统依赖见 `materials`。
