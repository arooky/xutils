"""在已隔离的子进程环境中直接验收指定 runx 二进制。仅操作本次临时夹具。"""
import base64
import hashlib
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time

BIN = Path(sys.argv[1]).resolve()
PAYLOAD = b"\x00\xff\xe4\xb8\xad\\\t\n\r\n\x1b[2J" + b"x" * 9000
SECRET = "runx-synthetic-private-marker"


def run(*args, code=0, **kwargs):
    p = subprocess.run([BIN, *map(str, args)], capture_output=True, timeout=20, **kwargs)
    assert p.returncode == code, (args, p.returncode, code)
    assert SECRET.encode() not in p.stderr
    return p


def envelope(*args, code=0):
    data = json.loads(run(*args, "--json", code=code).stdout)
    assert data["command"] == "output" and data["ok"] == (code == 0)
    return data["result"] if not code else data["error"]["code"]


def snapshot(record):
    return {p.name: (p.stat().st_mtime_ns, hashlib.sha256(p.read_bytes()).digest())
            for p in record.iterdir()}


def check_tty(record):
    if os.name == "nt":
        # 独立隐藏控制台中打开真实 CONOUT$ 作为子进程标准输出。
        script = ("import subprocess,sys; "
                  "out=open('CONOUT$', 'wb', buffering=0); "
                  "sys.exit(subprocess.run(sys.argv[1:], stdout=out).returncode)")
        startup = subprocess.STARTUPINFO()
        startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
        startup.wShowWindow = 0
        p = subprocess.run([sys.executable, "-I", "-c", script, BIN, "output", record, "--raw"],
                           creationflags=subprocess.CREATE_NEW_CONSOLE, startupinfo=startup, timeout=20)
        assert p.returncode == 2, ("TTY", p.returncode)
    else:
        import pty
        master, slave = pty.openpty()
        try:
            p = subprocess.run([BIN, "output", record, "--raw"], stdout=slave,
                               stderr=subprocess.PIPE, timeout=20)
            assert p.returncode == 2 and p.stderr
        finally:
            os.close(master)
            os.close(slave)


def check_permission(record, *, legacy):
    path = record / "stdout"
    if os.name == "nt":
        import ctypes
        name = ctypes.create_unicode_buffer(257)
        length = ctypes.c_uint(257)
        assert ctypes.windll.advapi32.GetUserNameW(name, ctypes.byref(length))
        principal = name.value
        subprocess.run(["icacls", path, "/deny", principal + ":(RD)"], check=True)
    else:
        path.chmod(0)
    try:
        if legacy:
            assert run("show", record, "--json").returncode == 0
        else:
            assert json.loads(run("show", record, "--json", code=5).stdout)["error"]["code"] == "permission_denied"
        assert json.loads(run("compare", record, record, "--json", code=5).stdout)["error"]["code"] == "permission_denied"
        assert envelope("output", record, code=5) == "permission_denied"
    finally:
        if os.name == "nt":
            subprocess.run(["icacls", path, "/remove:d", principal], check=True)
        else:
            path.chmod(0o600)


def suite(root):
    start = time.perf_counter()
    assert run("--version").stdout.strip() == b"runx 0.14.0"
    elapsed = (time.perf_counter() - start) * 1000
    print(f"首次 --version（含进程启动） {elapsed:.1f} ms，二进制 {BIN.stat().st_size} 字节", flush=True)
    for args in [("--help",), ("output", "--help")]:
        help_text = run(*args).stdout
        if args[0] == "output":
            assert b"--tail-bytes" not in help_text.split(b"--help", 1)[0]
        for line in (b"runx output runx-out --stream stdout --offset 0 --limit 4 --json",
                     b"runx output runx-out --stream stderr -q"):
            assert line in help_text
    os.chdir(root)
    record = Path("runx-out")
    source = Path("source.bin")
    source.write_bytes(PAYLOAD)
    child = ("import os,sys; os.write(1,open(sys.argv[1],'rb').read()); "
             "os.write(2,b'err\\x00\\xff'); sys.exit(7)")
    run("--out", record, "--tee", "--tail-bytes", "8", "--", sys.executable,
        "-I", "-c", child, source, code=1)
    assert json.loads(run("show", record, "--tail-bytes", "8", "--json").stdout)["result"]["exit_code"] == 7
    initial = snapshot(record)
    if sys.platform == "linux":
        nested = Path("real") / record
        Path("real/sub").mkdir(parents=True)
        Path("jump").symlink_to("real/sub", target_is_directory=True)
        run("--out", nested, "--", sys.executable, "-I", "-c", "import os; os.write(1,b'physical')")
        through_link = Path("jump/..") / record
        actual = envelope("output", through_link)
        assert actual["text"] == "physical" and Path(actual["record_dir"]).samefile(nested)
        assert run("output", through_link, "--raw").stdout == b"physical"
        assert json.loads(run("show", through_link, "--json").stdout)["result"]["exit_code"] == 0
        run("compare", nested, through_link)
        run("compare", record, through_link, code=1)
        assert initial == snapshot(record)
    assert envelope("output", record, "--stream", "stdout", "--offset", "0", "--limit", "4")["bytes"] == 4
    assert run("output", record, "--stream", "stderr", "-q").stdout.decode() == "err\\u0000\ufffd"
    for name, payload in [("stdout", PAYLOAD), ("stderr", b"err\0\xff")]:
        for offset, limit in [(0, None), (0, 13), (3, 1), (len(payload), 1), (2**63-1, None)]:
            args = ["output", record, "--stream", name, "--offset", str(offset)]
            if limit:
                args += ["--limit", str(limit)]
            expected = payload[offset:offset+(limit or 4096)]
            r = envelope(*args)
            assert r == dict(record_dir=str(record.resolve()), stream=name, total_bytes=len(payload),
                             offset=offset, bytes=len(expected), truncated=offset+len(expected)<len(payload),
                             base64=base64.b64encode(expected).decode(), text=expected.decode(errors="replace"))
            binary = run(*args, "--raw")
            assert binary.stdout == payload[offset:offset+limit if limit else None] and not binary.stderr
    for flags in [[], ["-q"], ["-v"]]:
        p = run("output", record, "--limit", "13", *flags)
        assert b"\\u0000" in p.stdout and b"\\u001b" in p.stdout and b"\x1b" not in p.stdout
    assert initial == snapshot(record)
    print("双流往返、帮助示例、范围、转义与历史只读性通过", flush=True)

    missing = root / "absent"
    for flags in [["--offset"], ["--limit"], ["--stream"], ["--raw", "--json"], ["--"],
                  ["--timeout","1s"], ["--tee"], ["--env"], ["--out","d"], ["--dry-run"],
                  ["--tail-bytes","4"], ["--unknown"], ["--offset","1","--offset","2"],
                  ["--stream","stdout","--stream","stderr"], ["--limit","1","--limit","1"]]:
        run("output", missing, *flags, code=2)
    for value in ["", "-1", "+1", " 1", "１", "1x", str(2**63)]:
        assert envelope("output", missing, "--offset", value, code=3) == "invalid_range"
    for value in ["0","1048577"]:
        assert envelope("output", missing, "--limit", value, code=3) == "invalid_range"
    assert envelope("output", missing, "--stream", "both", code=3) == "invalid_stream"
    assert envelope("output", missing, code=4) == "record_not_found"
    assert json.loads(run("--json", "--", "output", code=4).stdout)["command"] == "runx"
    check_tty(record)
    check_permission(record, legacy=False)
    print("参数优先级、真实终端拒绝、权限夹具通过", flush=True)

    metadata = record / "run.json"
    original = json.loads(metadata.read_text("utf-8"))
    assert original["record_version"] == 2
    for name in ("stdout", "stderr"):
        assert original.pop(name + "_sha256") == hashlib.sha256((record / name).read_bytes()).hexdigest()
    original.update(record_version=1, version="0.7.5")
    metadata.write_text(json.dumps(original), encoding="utf-8")
    check_permission(record, legacy=True)
    result = original["result"]
    (record / "stderr").write_bytes(b"")
    result.update(argv=["missing-" + SECRET], command=SECRET, out_dir=str(missing), stderr_bytes=0)
    for status in ["cancelled", "timed_out"]:
        result[status] = True
        metadata.write_text(json.dumps(original),encoding="utf8")
        assert envelope("output", record, code=3) == "invalid_record"
        assert run("output", record, "--raw", code=3).stdout == b""
        result.update(exit_code=None, timeout_ms=100 if status == "timed_out" else None)
        original["error"]["code"] = "timeout" if status == "timed_out" else "cancelled"
        metadata.write_text(json.dumps(original),encoding="utf8")
        assert envelope("output",record,"--stream","stderr")["bytes"] == 0
        assert run("output",record,"--limit","2","-v").returncode == 0
        result[status] = False
        result.update(exit_code=7, timeout_ms=None)
        original["error"]["code"] = "nonzero_exit"
    metadata.write_text("{", encoding="utf8")
    assert envelope("output", record, code=3) == "invalid_record"
    original["record_version"] = 3
    metadata.write_text(json.dumps(original),encoding="utf8")
    assert envelope("output", record, code=3) == "invalid_record"
    original["record_version"] = 1
    cap = record / "stdout"
    with cap.open("wb") as f:
        f.truncate(8*1024*1024)
    metadata.write_text(json.dumps(original),encoding="utf8")
    assert envelope("output", record, code=3) == "invalid_record"
    result["stdout_bytes"] = cap.stat().st_size
    metadata.write_text(json.dumps(original),encoding="utf8")
    exported = root / "export.bin"
    with exported.open("wb") as out:
        p = subprocess.run([BIN,"output",record,"--raw"], stdout=out, timeout=20)
        assert p.returncode == 0
    with exported.open("rb") as a, cap.open("rb") as b:
        assert hashlib.file_digest(a,"sha256").digest() == hashlib.file_digest(b,"sha256").digest()
    p = subprocess.Popen([BIN,"output",record,"--raw"], stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    assert p.stdout.read(128) == bytes(128)
    p.stdout.close()
    assert p.wait(timeout=20) == 1 and p.stderr.read(), "断管应报告 output_io/1"
    for mode in ([], ["--json"]):
        read_fd, write_fd = os.pipe()
        os.close(read_fd)
        try:
            failed = subprocess.run([BIN,"output",record,*mode], stdout=write_fd,
                                    stderr=subprocess.PIPE, timeout=20)
            assert failed.returncode == 1 and failed.stderr
        finally:
            os.close(write_fd)
    cap.unlink()
    if os.name != "nt":
        cap.symlink_to(exported)
        assert envelope("output", record, code=3) == "invalid_record"
        cap.unlink()
        os.mkfifo(cap)
        assert envelope("output", record, code=3) == "invalid_record"
        cap.unlink()
    assert envelope("output",record,code=3) == "invalid_record"
    print("损坏记录、历史状态、大文件导出与真实断管通过", flush=True)
    if "--aot" in sys.argv[2:]:
        assert BIN.stat().st_size < 15_000_000 and elapsed < 100, "AOT 预算"


if "--fixtures" in sys.argv:
    tmp=Path(sys.argv[sys.argv.index("--fixtures")+1]).resolve();tmp.mkdir(parents=True,exist_ok=False)
    previous=Path.cwd()
    try:suite(tmp)
    finally:os.chdir(previous)
else:
    with tempfile.TemporaryDirectory(prefix="runx-accept-") as tmp:
        previous=Path.cwd()
        try:suite(Path(tmp))
        finally:os.chdir(previous)
