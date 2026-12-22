"""用真实 Zsh 行编辑器按 Tab，不按回车执行命令。"""
import os
from pathlib import Path
import pty
import select
import shlex
import subprocess
import sys
import time


zsh, completion = sys.argv[1:]
settings = []
if prefix := os.getenv("LOGX_ZSH_PREFIX"):
    modules = list((Path(prefix) / "usr/lib").glob("*/zsh/*"))
    functions = (Path(prefix) / "usr/share/zsh/functions").rglob("*")
    settings += [
        "module_path=(" + shlex.join(map(str, modules)) + " $module_path)",
        "fpath=(" + shlex.join(str(p) for p in functions if p.is_dir()) + " $fpath)",
    ]

# 读取编辑器实际缓冲区，避免依赖终端绘制和定时采样。
settings += [
    "autoload -Uz compinit",
    "compinit -D -i",
    "source " + shlex.quote(completion),
    "PROMPT='READY> '",
    'capture() { print -r -- "RESULT:$BUFFER." >&2; BUFFER="" }',
    "zle -N capture",
    "bindkey '^X' capture",
]
Path(".zshrc").write_text("\n".join(settings) + "\n", encoding="utf-8")
master, slave = pty.openpty()
env = dict(os.environ, ZDOTDIR=os.getcwd(), TERM="xterm")
process = subprocess.Popen([zsh, "-d", "-i"], stdin=slave, stdout=slave, stderr=slave,
                           env=env, start_new_session=True)
os.close(slave)


def receive(marker):
    data = bytearray()
    deadline = time.monotonic() + 3
    while marker not in data:
        if not select.select([master], [], [], max(0, deadline - time.monotonic()))[0]:
            raise RuntimeError((marker, data))
        data.extend(os.read(master, 4096))
    return bytes(data)


try:
    receive(b"READY> ")
    for query, expected in [
        ("logx --buck", "logx --bucket"),
        ("logx --compare-w", "logx --compare-window"),
        ("logx --group-b", "logx --group-by"),
        ("logx --group-w", "logx --group-with"),
        ("logx --ratio-f", "logx --ratio-field"),
        ("logx --ratio-field --lev", "logx --ratio-field --lev"),
        ("logx --top", "logx --top"),
        ("logx --complet", "logx --completion"),
        ("logx --completion z", "logx --completion zsh"),
        ("logx --input-format j", "logx --input-format jsonl"),
        ("logx --level er", "logx --level error"),
        ("logx -- --complet", "logx -- --complet"),
    ]:
        os.write(master, query.encode() + b"\t\x18")
        data = receive(b".\r\n")
        actual = data.split(b"RESULT:", 1)[1].split(b".", 1)[0].decode().rstrip()
        if actual != expected:
            raise RuntimeError((query, expected, actual))
    os.write(master, b"\x04")
    if process.wait(timeout=3) != 0:
        raise RuntimeError("Zsh 退出失败")
finally:
    if process.poll() is None:
        process.kill()
        process.wait()
    os.close(master)
