# xutils

xutils 是一组用于文件处理、日志分析和系统诊断的命令行工具，支持 Windows 和 Linux。

两台机器导出的 CSV 看起来一样。`encx` 显示了编码和换行符的差异。

```console
$ encx -q local.csv export.csv
local.csv utf-8 lf
export.csv utf-8-bom crlf
```

定时导出时，可以让 `waitx` 等到文件大小和修改时间连续两秒不变，再调用 `encx` 检查。等待上限为 30 秒。

```sh
waitx -q file export.csv --stable-for 2s --timeout 30s -- encx -q export.csv
```

## 安装

### Windows

在 PowerShell 中使用 Scoop。首次安装时先添加软件源。

```powershell
scoop bucket add xutils https://github.com/arooky/xutils.git
scoop install xutils/encx xutils/waitx
```

安装整套工具用 `scoop install xutils/xutils-all`。

### Linux

<details>
<summary>首次安装时添加 xutils APT 软件源</summary>

<!-- xutils:apt (scripts/dev.py sync-apt) -->

适用于 amd64。需要 Bash、`curl`、`gpg`、`gpgv` 和 `sudo`。

从独立可信渠道核对主密钥的完整指纹。无法确认时请停止。

在 Bash 提示时粘贴核实过的 40 位十六进制指纹，不含空格。

首次添加前，检查 `/etc/apt/sources.list` 和 `/etc/apt/sources.list.d/` 里的 `.list`、`.sources` 文件。若已有 `https://arooky.github.io/xutils/apt`，先核对地址和 `Signed-By`，避免重复添加。以下命令先验证主密钥和索引签名，写入时保留已有文件。

```bash
(
  set -euo pipefail
  read -r -p "xutils APT 主密钥指纹： " expected < /dev/tty
  expected=${expected^^}
  [[ "$expected" =~ ^[A-F0-9]{40}$ ]] || {
    echo '需要完整的 40 位主密钥指纹。' >&2
    exit 1
  }
  key=/etc/apt/keyrings/xutils.gpg
  source_file=/etc/apt/sources.list.d/xutils.sources
  for target in "$key" "$source_file"; do
    [[ ! -e "$target" && ! -L "$target" ]] || {
      printf '已有文件或链接，请先核对 %s\n' "$target" >&2
      exit 1
    }
  done
  tmp=$(mktemp -d)
  trap 'rm -rf -- "$tmp"' EXIT
  curl -fsSL --proto '=https' https://arooky.github.io/xutils/apt/xutils.gpg -o "$tmp/xutils.gpg"
  primary=$(gpg --no-options --homedir "$tmp" --batch --with-colons --show-keys "$tmp/xutils.gpg" |
    awk -F: '$1 == "pub" {n++; main=1} $1 == "sub" {main=0}
      $1 == "fpr" && main {print $10; main=0}
      END {if (n != 1) exit 1}')
  [[ "$primary" == "$expected" ]] || {
    echo '主密钥指纹不符，已停止安装。' >&2
    exit 1
  }
  curl -fsSL --proto '=https' https://arooky.github.io/xutils/apt/dists/stable/InRelease -o "$tmp/InRelease"
  gpgv --keyring "$tmp/xutils.gpg" "$tmp/InRelease"
  cat > "$tmp/xutils.sources" <<'EOF'
Types: deb
URIs: https://arooky.github.io/xutils/apt
Suites: stable
Components: main
Architectures: amd64
Signed-By: /etc/apt/keyrings/xutils.gpg
EOF
  put_new() (
    target=$2
    staged=$(sudo mktemp -- "${target%/*}/.xutils.XXXXXXXXXX")
    trap 'sudo rm -f -- "$staged"' EXIT
    sudo install -m 0644 -- "$1" "$staged"
    sudo ln -T -- "$staged" "$target"
  )
  sudo mkdir -p -- /etc/apt/keyrings /etc/apt/sources.list.d
  put_new "$tmp/xutils.gpg" "$key"
  put_new "$tmp/xutils.sources" "$source_file"
  sudo apt update -o APT::Update::Error-Mode=any
)
```

如命令报错，请停止安装，检查网络、系统时间和 xutils APT 主密钥指纹。写入中断时，公钥可能已就位。若仅最后的 `apt update` 失败，两份文件都已写入，排除故障后只需重试更新。请先核对已有文件的来源和内容，不要直接覆盖或跳过签名检查。

<!-- /xutils:apt -->

</details>

```sh
sudo apt install xutils-encx xutils-waitx
```

安装整套工具用 `sudo apt install xutils-all`。

### 便携包

[Releases](https://github.com/arooky/xutils/releases/latest) 提供 Windows 和 Linux 的 x64 便携包。系统要求与校验方法见[安装指南](docs/user/install.md)。

## 命令

用 `--help` 查看中文帮助和示例，用 `--json` 将结果交给脚本处理。

| 用途 | 命令 |
| --- | --- |
| 文件与目录 | `recentx` 找最近改动的文件<br>`sizex` 统计大小和磁盘占用<br>`emptyx` 找空目录和空文件<br>`newerx` 比较修改时间<br>`watchfile` 监视文件变化 |
| 文件内容 | `headx` 识别文件格式<br>`hashx` 校验文件和目录<br>`encx` 检查或转换编码与换行符 |
| 文本与日志 | `diffline` 比较文本差异<br>`linex` 统计行数和行长<br>`logx` 筛选、跟踪和汇总日志 |
| 配置与环境 | `jsoncheck` 校验 JSON、按路径取值<br>`kvx` 读取和比较配置<br>`envx` 查询环境变量<br>`driftx` 比较环境快照 |
| 路径与程序 | `pathx` 拆分、转换和比较路径<br>`whichx` 查找程序并解释命中顺序 |
| 进程 | `ownx` 查找占用端口或文件的进程<br>`pidofx` 按名称查进程号<br>`proctree` 追溯父子进程 |
| 网络 | `urlx` 解析和编解码网址<br>`dnsx` 查询和比较 DNS 记录<br>`portcheck` 检测端口连通性 |
| 运行命令 | `runx` 记录并比较运行结果<br>`timex` 计时<br>`waitx` 等待条件满足<br>`retryx` 在失败后重试<br>`exitx` 解释退出码 |
| Git | `gitrecent` 汇总近期提交<br>`gitwhy` 追溯文件或某行代码的改动 |

## 参与开发

报告问题时，请附上系统、工具版本、复现命令、预期和实际结果。请先移除日志中的敏感信息。提交修复时，请带上能复现问题的测试。各工具的构建方式见[开发指南](docs/development/README.md)。

## 许可

xutils 采用 [MIT 许可](LICENSE)。第三方组件的许可文本随包提供。
