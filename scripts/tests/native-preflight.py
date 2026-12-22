"""在本机检查 Zsh 补全环境或 Whichx 跨卷条件，输出一份 UTF-8 JSON。"""

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


PROBE = """\
zmodload zsh/complete || exit 10
autoload -Uz compinit && compinit -D -i || exit 11
compdef _default xutils_probe || exit 12
[[ ${_comps[xutils_probe]} == _default ]] || exit 13
whence -w compdef compadd
"""


def completion(shell):
    exe = shutil.which(shell)
    if not exe:
        raise ValueError(f"未找到可执行的 Zsh，请检查路径 {shell}")
    with tempfile.TemporaryDirectory(prefix="xutils-zsh-") as folder:
        script = Path(folder) / "probe.zsh"
        script.write_text(PROBE, encoding="utf-8", newline="\n")
        # 与实际补全驱动一样通过 -f 运行文件，保留维护者设置的 FPATH。
        proc = subprocess.run([os.path.abspath(exe), "-f", str(script)], env=dict(os.environ, ZDOTDIR=folder),
                              cwd=folder, stdin=subprocess.DEVNULL, capture_output=True, timeout=15)
    if (proc.returncode != 0 or proc.stderr
            or proc.stdout.splitlines() != [b"compdef: function", b"compadd: builtin"]):
        reason = (proc.stderr or proc.stdout)[:600].decode("utf-8", "replace").strip()
        raise ValueError(f"Zsh 补全未就绪，检查 zsh/complete 模块与 FPATH 中的 compinit。"
                         f"子进程退出 {proc.returncode}。{reason}")
    return {"zsh": os.path.abspath(exe), "compinit": True, "compdef": True, "compadd": True}


def select_root(source, roots, volume):
    current = volume(source)
    if not current:
        raise ValueError("无法确认临时目录位于就绪的本地固定卷")
    for root in roots:
        if source.casefold() == root.casefold():
            continue
        other = volume(root)
        if other and current.casefold() != other.casefold():
            return root
    raise ValueError("未找到不同于临时目录且可用的本地固定卷，不能确认跨卷行为")


def cross_drive():
    if sys.platform != "win32":
        raise ValueError("Whichx 跨卷预检需要 Windows")
    import ctypes

    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    get_temp = getattr(kernel, "GetTempPath2W", kernel.GetTempPathW)
    buf = ctypes.create_unicode_buffer(32768)
    if not 0 < get_temp(len(buf), buf) < len(buf):
        raise ValueError("无法获取 Windows 临时目录")
    source = Path(buf.value).anchor
    if len(source) != 3 or source[1] != ":":
        raise ValueError("需要本地盘符临时目录")

    def volume(root):
        if kernel.GetDriveTypeW(root) != 3:  # DRIVE_FIXED
            return None
        name = ctypes.create_unicode_buffer(64)
        if not kernel.GetVolumeNameForVolumeMountPointW(root, name, len(name)):
            return None
        try:
            # 只切换当前预检进程的目录，不枚举卷内容或写入卷根。
            os.chdir(root)
        except OSError:
            return None
        return name.value

    original = Path.cwd()
    try:
        other = select_root(source, os.listdrives(), volume)
    finally:
        os.chdir(original)
    return {"temp_root": source, "other_root": other}


def main():
    parser = argparse.ArgumentParser(
        description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter,
        epilog="示例\npython3 -B scripts/tests/native-preflight.py --zsh zsh\n"
               "python -B scripts/tests/native-preflight.py --cross-drive\n"
               "退出码 0 就绪，1 检查失败，2 参数错误。仅预检，实际产品仍须单独验收。")
    group = parser.add_mutually_exclusive_group(required=True)
    group.add_argument("--zsh", metavar="程序", help="用指定的 Zsh 加载补全模块并注册补全函数")
    group.add_argument("--cross-drive", action="store_true", help="确认 Windows 临时目录之外的可用固定卷")
    args = parser.parse_args()
    try:
        result = cross_drive() if args.cross_drive else completion(args.zsh)
    except (ValueError, OSError, subprocess.TimeoutExpired) as error:
        result = {"ok": False, "error": str(error)}
    else:
        result["ok"] = True
    sys.stdout.buffer.write((json.dumps(result, ensure_ascii=False) + "\n").encode("utf-8"))
    return 0 if result["ok"] else 1


if __name__ == "__main__":
    raise SystemExit(main())
