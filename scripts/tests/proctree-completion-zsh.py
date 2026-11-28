"""在私有 PTY 中按 Tab 并读取 ZLE 缓冲区；不执行待补全命令。"""

import argparse
import os
from pathlib import Path
import pty
import re
import select
import shlex
import signal
import subprocess
import tempfile
import time

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--zsh", required=True)
parser.add_argument("--prefix", default="")
parser.add_argument("--completion", required=True)
args = parser.parse_args()
with tempfile.TemporaryDirectory(prefix="proctree-zsh-") as temporary:
    root = Path(temporary)
    lines = []
    if args.prefix:
        prefix = Path(args.prefix)
        modules = list((prefix / "usr/lib").glob("*/zsh/*"))
        assert modules, "私有 Zsh 模块缺失"
        functions = [p for p in (prefix / "usr/share/zsh/functions").rglob("*") if p.is_dir()]
        lines += ["module_path=(" + " ".join(shlex.quote(str(p)) for p in modules) + " $module_path)",
                  "fpath=(" + " ".join(shlex.quote(str(p)) for p in functions) + " $fpath)"]
    lines += ["autoload -Uz compinit", "compinit -D -i",
              "source " + shlex.quote(args.completion),
              "PROMPT='PROCTREE_READY> '", "RPROMPT=''", "unsetopt BEEP", "KEYTIMEOUT=1", "bindkey -e",
              "_capture() { print -r -- \"__BUFFER__${BUFFER}__END__\"; BUFFER=''; zle reset-prompt; }",
              "zle -N _capture", "bindkey '^G' _capture"]
    (root / ".zshrc").write_text("\n".join(lines) + "\n", encoding="utf-8")
    master, slave = pty.openpty()
    process = subprocess.Popen([args.zsh, "-d", "-i"], stdin=slave, stdout=slave, stderr=slave,
                               env=dict(os.environ, ZDOTDIR=str(root), TERM="xterm"),
                               start_new_session=True)
    os.close(slave)

    def collect(seconds):
        end = time.monotonic() + seconds
        data = bytearray()
        while time.monotonic() < end:
            ready, _, _ = select.select([master], [], [], min(.1, max(0, end-time.monotonic())))
            if ready:
                block = os.read(master, 65536)
                if not block:
                    break
                data += block
        return data.decode("utf-8", "replace")

    cases = [
        ("proctree --complet", "proctree --completion="),
        ("proctree --completion z", "proctree --completion zsh"),
        ("proctree --completion=z", "proctree --completion=zsh"),
        ("proctree --format d", "proctree --format dot"),
        ("proctree --show path,m", "proctree --show path,memory"),
        ("proctree --show=path,m", "proctree --show=path,memory"),
        ("proctree --name proctree --anc", "proctree --name proctree --ancestors"),
        ("proctree -- --complet", "proctree -- --complet"),
        ("proctree --man --complet", "proctree --man --complet"),
        ("proctree --completion bash --complet", "proctree --completion bash --complet"),
        ("proctree --pid --complet", "proctree --pid --complet"),
    ]
    try:
        initial = ""
        for _ in range(50):
            initial += collect(.1)
            if "PROCTREE_READY> " in initial:
                break
        assert "PROCTREE_READY> " in initial, initial
        for query, expected in cases:
            os.write(master, query.encode() + b"\t")
            rendered = collect(.4)
            os.write(master, b"\x07")
            rendered += collect(.2)
            matches = re.findall(r"__BUFFER__(.*?)__END__", rendered)
            assert matches, (query, rendered)
            actual = matches[-1].rstrip(" ,")
            assert actual == expected, (query, expected, actual, rendered)
        os.write(master, b"\x04")
        process.wait(timeout=3)
        assert process.returncode == 0, process.returncode
        print(f"Zsh 真实 Tab 消费：{len(cases)} 项通过")
    finally:
        if process.poll() is None:
            os.killpg(process.pid, signal.SIGKILL)
            process.wait()
        os.close(master)
