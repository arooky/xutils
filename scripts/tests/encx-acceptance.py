#!/usr/bin/env python3
"""encx 专项验收：仅使用自建数据；双流、原生码、源 SHA、产物哈希逐条存证。"""
import argparse
import base64
import ctypes
import hashlib
import json
import os
from pathlib import Path
import re
import shlex
import signal
import socket
import subprocess
import sys
import tempfile
import time

parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument("--exe", type=Path, required=True)
parser.add_argument("--repo", type=Path, required=True)
parser.add_argument("--logs", type=Path, required=True)
parser.add_argument("--fault-library", type=Path)
args = parser.parse_args()
exe, repo, logs = args.exe.resolve(), args.repo.resolve(), args.logs.resolve()
logs.mkdir(parents=True, exist_ok=False)
sha = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=repo, text=True).strip()
metadata = dict(sha=sha, platform=sys.platform, cwd=str(repo), shell="Python subprocess（无 shell 解释）",
                artifact=str(exe), artifact_sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
                uid=os.geteuid() if os.name == "posix" else None,
                harness_sha256=hashlib.sha256(Path(__file__).read_bytes()).hexdigest())
(logs / "metadata.json").write_text(json.dumps(metadata, ensure_ascii=False, indent=2), encoding="utf-8")
records, groups = [], []


def check(value, message="断言失败"):
    if not value:
        raise AssertionError(message)


def run(label, argv, expected=0, body=b"", **kwargs):
    cmd = [str(exe), *map(str, argv)]
    start = time.monotonic()
    try:
        p = subprocess.run(cmd, cwd=repo, input=body, capture_output=True, timeout=8, **kwargs)
    except subprocess.TimeoutExpired as error:
        records.append(dict(label=label, command=cmd, status="timeout", elapsed=time.monotonic()-start))
        raise AssertionError(f"{label} 超时") from error
    record = dict(label=label, command=cmd, exit_code=p.returncode, expected_exit=expected,
                  elapsed=time.monotonic()-start, stdin_base64=base64.b64encode(body).decode(),
                  stdout_base64=base64.b64encode(p.stdout).decode(),
                  stderr_base64=base64.b64encode(p.stderr).decode(),
                  status="passed" if p.returncode == expected else "failed")
    if "env" in kwargs:
        record["environment"] = {k: v for k, v in kwargs["env"].items() if k.startswith("ENCX_TEST_") or k in ("LD_PRELOAD", "NO_COLOR")}
    records.append(record)
    check(p.returncode == expected, f"{label}: 预期 {expected} 实际 {p.returncode}; {p.stdout!r} {p.stderr!r}")
    return p


def jrun(label, argv, expected=0, body=b"", **kwargs):
    p = run(label, [*argv, "--json"], expected, body, **kwargs)
    j = json.loads(p.stdout)
    check(j["tool"] == "encx" and j["version"] == version)
    check(j["ok"] == (expected == 0))
    check(b"\x1b[" not in p.stdout)
    return j


def group(name, action):
    before = len(records)
    try:
        action()
        groups.append(dict(name=name, status="passed", commands=len(records)-before))
    except Exception as error:
        groups.append(dict(name=name, status="failed", commands=len(records)-before, error=str(error)))
    finally:
        print(json.dumps(groups[-1], ensure_ascii=False), flush=True)
        (logs / "commands.json").write_text(json.dumps(records, ensure_ascii=False, indent=2), encoding="utf-8")
        (logs / "summary.json").write_text(json.dumps(groups, ensure_ascii=False, indent=2), encoding="utf-8")


version = run("版本", ["--version"]).stdout.decode().strip().split()[-1]
check(version == "0.15.0")
gnu = os.name == "nt"


def examples():
    # 当前帮助按根/操作分层；保留所有真实示例执行和写回/备份断言。
    command = [sys.executable, str(repo / "xutils-cpp/tests/encx/help-tasks.py"),
               "--exe", str(exe), "--out", str(logs / "help-examples")]
    p = subprocess.run(command, capture_output=True, timeout=60)
    records.append(dict(label="分层帮助真实示例", command=command, exit_code=p.returncode,
                        stdout_base64=base64.b64encode(p.stdout).decode(),
                        stderr_base64=base64.b64encode(p.stderr).decode()))
    check(p.returncode == 0, repr(p.stdout + p.stderr))
    report = json.loads((logs / "help-examples/summary.json").read_text(encoding="utf-8"))
    check(report["failed"] == 0)


def codec_matrix():
    def convert(label, body, source, target, expected=0):
        return run(label, ["convert", "-", "--from", source, "--to", target], expected, body).stdout

    mapping = {"5c": "\\", "7e": "~", "8160": "\u301c" if gnu else "\uff5e",
               "8740": "\u2460", "fa40": "\u2170", "fa5c": "\u7e8a", "f040": "\ue000", "81e0": "\u2252"}
    mapping.update({"fa4a": "\u2160", "fa54": "\uffe2"} if gnu else {"8754": "\u2160", "81ca": "\uffe2"})
    for raw, text in mapping.items():
        b, u = bytes.fromhex(raw), text.encode()
        check(convert("CP932解码-"+raw, b, "CP932", "utf-8") == u)
        check(convert("CP932编码-"+raw, u, "utf-8", "mS932") == b)
    for raw in ("ed40", "eef9", "8790", "82", "827f", "8200", *(("8754",) if gnu else ("fa4a", "fa54"))):
        check(convert("CP932 exact拒绝-"+raw, b"A"+bytes.fromhex(raw), "cp932", "utf-8", 3) == b"")
    for text in ("\u00a5", "\u203e", "\U0001f600", "\u20ac", "\U000e0001", "\uff5e" if gnu else "\u301c"):
        check(convert("CP932不可表示-"+ascii(text), b"A"+text.encode(), "utf-8", "cp932", 3) == b"")

    count = 0
    for byte in range(256):
        body = bytes([byte])
        if byte in (0x81, 0x8d, 0x8f, 0x90, 0x9d):
            check(convert(f"1252未分配解码-{byte:02x}", b"A"+body, "windows-1252", "utf-8", 3) == b"")
            check(convert(f"1252未分配码位编码-{byte:02x}", b"A"+chr(byte).encode(), "utf-8", "cp1252", 3) == b"")
        else:
            expected = body.decode("cp1252").encode()
            check(convert(f"1252已分配解码-{byte:02x}", body, "Cp1252", "utf-8") == expected)
            check(convert(f"1252已分配编码-{byte:02x}", expected, "utf-8", "WINDOWS-1252") == body)
            count += 1
    check(count == 251)
    for enc in ("cp932", "windows-1252"):
        for body in (b"A\xc0\x80", b"A\xed\xa0\x80", b"A\xf4\x90\x80\x80", b"A\xf0\x9f"):
            check(convert("非法UTF8-"+enc+"-"+body.hex(), body, "utf-8", enc, 3) == b"")
        for body in ("A😀".encode(), "A\U000e0001".encode()):
            check(convert("不可表示无部分输出-"+enc+"-"+body.hex(), body, "utf-8", enc, 3) == b"")
        check(convert("空输入-"+enc, b"", enc, "utf-8") == b"")
    check(convert("1252欧元区别", b"\x80", "cp1252", "utf-8") == "€".encode())
    check(convert("Latin1控制码区别", b"\x80", "latin-1", "utf-8") == "\u0080".encode())
    check(convert("Latin1全256", convert("Latin1解码", bytes(range(256)), "latin1", "utf-8"), "utf-8", "latin1") == bytes(range(256)))
    for raw, text in (("5c", "¥"), ("7e", "‾"), ("8160", "〜"), ("82a0", "あ")):
        check(convert("SJIS分离-"+raw, bytes.fromhex(raw), "SHIFT_JIS", "utf-8") == text.encode())
    for raw in ("8740", "ed40", "fa40"):
        check(convert("SJIS扩展拒绝-"+raw, bytes.fromhex(raw), "sjis", "utf-8", 3) == b"")
    if gnu:
        check(convert("SJIS用户区GNU", bytes.fromhex("f040"), "sjis", "utf-8") == "\ue000".encode())
    else:
        check(convert("SJIS用户区glibc拒绝", bytes.fromhex("f040"), "sjis", "utf-8", 3) == b"")


def names_and_detection():
    for enc in ("cp932", "MS932", "windows-1252", "CP1252", "latin-1", "shift_jis"):
        for argv in (["inspect", "absent", "--expect-encoding", enc],
                     ["find", "absent", "--not", enc],
                     ["newline", "absent", "--from", enc, "--to", "lf"]):
            check(jrun("白名单不扩-"+str(argv), argv, 2)["error"]["code"] == "usage_error")
    for enc in ("cp-932", "windows1252", "windows-31j", "MS_Kanji", "CP932//IGNORE", "WINDOWS-1252//TRANSLIT", "сp932"):
        for side in ("--from", "--to"):
            argv = ["convert", "absent", side, enc]
            if side == "--from":
                argv += ["--to", "utf-8"]
            check(jrun("非法名-"+str(argv), argv, 2)["error"]["code"] == "usage_error")
    cases = [(b"abc\n", "utf-8"), (b"\xef\xbb\xbfabc\r\n", "utf-8-bom"),
             (b"\xff\xfeA\0\n\0", "utf-16le"), (b"\xfe\xff\0A\0\n", "utf-16be"),
             (b"\xd6\xd0", "gbk"), (b"\x81\x30\x81\x30", "gb18030"),
             (b"A\0Z", None), (b"\x81", None), (b"\x87\x40", "gbk"), (b"\x80", None), (b"", "utf-8")]
    for i, (body, encoding) in enumerate(cases):
        j = jrun(f"检测{i}", ["inspect", "-"], body=body)
        check(j["result"]["files"][0]["encoding"] == encoding)
        if encoding:
            auto = jrun(f"auto不扩{i}", ["convert", "-", "--to", "utf-8"], body=body)
            check(auto["result"]["files"][0]["encoding_from"] == encoding)
    for enc, body in (("utf-8", b"A"), ("utf-8-bom", b"\xef\xbb\xbfA"),
                      ("utf-16le", b"\xff\xfeA\0"), ("utf-16be", b"\xfe\xff\0A"),
                      ("gbk", b"\xd6\xd0"), ("gb18030", b"\x81\x30\x81\x30")):
        check(jrun("find精确-"+enc, ["find", "-", "--not", enc], body=body)["result"]["match_count"] == 0)
    check(jrun("find-BOM区别", ["find", "-", "--not", "utf8"], 1, b"\xef\xbb\xbfA")["error"]["code"] == "not_utf8")
    check(jrun("expect不匹配", ["inspect", "-", "--expect-newline", "crlf"], 1, b"A\n")["error"]["code"] == "expect_mismatch")
    check(jrun("找不到", ["inspect", "absent"], 4)["error"]["code"] == "not_found")
    check(jrun("非法exclude", ["inspect", "-", "--exclude", "["], 3)["error"]["code"] == "invalid_exclude")


def files_and_output():
    with tempfile.TemporaryDirectory(prefix="encx-accept-") as temp:
        root = Path(temp)
        for enc, raw, text in (("cp932", b"\x87\x40\r\n", "①\r\n".encode()),
                                ("cp1252", b"\x80\x91\x92\r\n", "€‘’\r\n".encode())):
            f = root / "文本 file.bin"
            bak = Path(str(f)+".bak")
            f.write_bytes(raw); bak.write_bytes(b"KEEP")
            before = (f.read_bytes(), f.stat().st_mtime_ns, bak.read_bytes(), bak.stat().st_mtime_ns)
            conflict = jrun("旧备份冲突-"+enc, ["convert", f, "--from", enc, "--to", "utf-8", "--backup", "--dry-run"], 3)
            check(conflict["error"]["code"] == "backup_conflict" and conflict["result"] is None)
            check(before == (f.read_bytes(), f.stat().st_mtime_ns, bak.read_bytes(), bak.stat().st_mtime_ns))
            bak.unlink()
            jrun("dry-run原样-"+enc, ["convert", f, "--from", enc, "--to", "utf-8", "--backup", "--dry-run"])
            check(before[:2] == (f.read_bytes(), f.stat().st_mtime_ns) and not bak.exists())
            j = jrun("文件正向-"+enc, ["convert", f, "--from", enc, "--to", "utf-8", "--backup"])
            check(f.read_bytes() == text and bak.read_bytes() == raw)
            stdin = jrun("stdin同源-"+enc, ["convert", "-", "--from", enc, "--to", "utf-8"], body=raw)
            expected = j["result"]["files"][0].copy(); expected["path"] = "-"
            check(stdin["result"]["files"][0] == expected)
            bak.unlink()
            jrun("文件反向-"+enc, ["convert", f, "--from", "utf-8", "--to", enc, "--backup"])
            check(f.read_bytes() == raw and bak.read_bytes() == text)
            bak.unlink()
            before = f.stat().st_mtime_ns
            check(not jrun("无变化-"+enc, ["convert", f, "--from", enc, "--to", enc, "--backup"])["result"]["files"][0]["changed"])
            check(before == f.stat().st_mtime_ns and not bak.exists())
            for flags in ([], ["-q"], ["-v"], ["--no-color"], ["-q", "-vv"]):
                p = run("stdin双流-"+enc+str(flags), ["convert", "-", "--from", enc, "--to", "utf-8", *flags], body=raw)
                check(p.stdout == text)
                check(bool(p.stderr) == (flags == ["-v"]))
            f.unlink()

        bad_cases = [("cp932", "utf-8", b"A\x82"), ("cp932", "utf-8", b"A\xed\x40"),
                     ("utf-8", "cp932", "A€".encode()), ("utf-8", "cp1252", "A😀".encode()),
                     *[("cp1252", "utf-8", b"A"+bytes([b])) for b in (0x81, 0x8d, 0x8f, 0x90, 0x9d)]]
        for i, (source, target, body) in enumerate(bad_cases):
            f = root / "bad.bin"; bak = Path(str(f)+".bak")
            f.write_bytes(body); bak.write_bytes(b"KEEP")
            before = (f.read_bytes(), f.stat().st_mtime_ns, bak.read_bytes())
            check(jrun(f"失败保原件{i}", ["convert", f, "--from", source, "--to", target], 3)["error"]["code"] == "decode_error")
            check(before == (f.read_bytes(), f.stat().st_mtime_ns, bak.read_bytes()))
            link = root / "link.bin"
            try:
                link.symlink_to(f)
            except OSError:
                check(os.name == "nt", "POSIX 必须实测符号链接")
                # Windows C++ 旧测试可能因无符号链接权限 SKIP，Linux 原生链接是必需门禁。
                records.append(dict(label="Windows符号链接能力", status="unavailable", reason="当前令牌不能创建符号链接；Linux门禁须实测"))
            else:
                before_link = link.readlink()
                run(f"失败保链接{i}", ["convert", link, "--from", source, "--to", target, "--backup"], 3)
                check(link.is_symlink() and link.readlink() == before_link)
                check(before == (f.read_bytes(), f.stat().st_mtime_ns, bak.read_bytes()))
                check(not Path(str(link)+".bak").exists())
                link.unlink()
            check(not Path(str(f)+".encx.tmp").exists())
            f.unlink(); bak.unlink()
        for body, source, expected in ((b"\xef\xbb\xbfA\n", "utf-8-bom", b"\xef\xbb\xbfA\r\n"),
                                        (b"\xff\xfeA\0\n\0", "utf-16le", b"A\0\r\0\n\0"),
                                        (b"\xfe\xff\0A\0\n", "utf-16be", b"\0A\0\r\0\n")):
            check(run("换行BOM-"+source, ["newline", "-", "--from", source, "--to", "crlf"], body=body).stdout == expected)
        f = root / "newline.txt"; f.write_bytes(b"A\nB\rC\r\n")
        jrun("换行实写backup", ["newline", f, "--to", "crlf", "--backup"])
        check(f.read_bytes() == b"A\r\nB\r\nC\r\n" and Path(str(f)+".bak").read_bytes() == b"A\nB\rC\r\n")
        f.unlink(); Path(str(f)+".bak").unlink()
        (root / "ok.txt").write_bytes(b"A\n"); (root / "noise.bin").write_bytes(b"\x81")
        check(jrun("目录exclude", ["find", root, "--exclude", "*.bin"])["result"]["match_count"] == 0)
        check(jrun("exclude大小写", ["find", root, "--exclude", "*.BIN"], 1)["result"]["match_count"] == 1)
        jrun("目录convert-exclude", ["convert", root, "--to", "utf-8-bom", "--exclude", "*.bin", "--dry-run"])
        check((root/"ok.txt").read_bytes() == b"A\n" and (root/"noise.bin").read_bytes() == b"\x81")
        for command, tail in (("inspect", []), ("find", []), ("convert", ["--to", "utf-8"]), ("newline", ["--to", "lf"])):
            jrun("stdin混用-"+command, [command, "-", root/"ok.txt", *tail], 2)
        for command in ("convert", "newline"):
            jrun("stdin拒绝backup-"+command, [command, "-", "--to", "utf-8" if command == "convert" else "lf", "--backup"], 2)
    for flags in ([], ["--no-color"], ["-q"], ["-vv"], ["-q", "-vv"]):
        env = os.environ.copy(); env["NO_COLOR"] = "1"
        p = run("颜色优先"+str(flags), ["inspect", "-", *flags], body=b"A\n", env=env)
        check(b"\x1b[" not in p.stdout)
        check(bool(p.stderr) == (flags == ["-vv"]))
    j = jrun("控制字符", ["inspect", "-", "--control-characters"], body=b"A\x1b\t\n\xc2\x80")
    check(j["result"]["files"][0]["control_character_count"] == 2)


def os_boundaries():
    with tempfile.TemporaryDirectory(prefix="encx-os-") as temp:
        root = Path(temp)
        commands = [("inspect", []), ("find", []), ("convert", ["--to", "utf-8-bom", "--dry-run"]),
                    ("newline", ["--to", "crlf", "--dry-run"])]
        denied = root/"denied"; denied.mkdir(); (denied/"hidden").write_bytes(b"A\n")
        file = root/"blocked"; file.write_bytes(b"A\n")
        readable = root/"ok"; readable.write_bytes(b"ok\n")
        if os.name == "posix":
            check(os.geteuid() != 0, "权限验收必须普通用户")
            file.chmod(0); denied.chmod(0)
            restore = lambda: (file.chmod(0o600), denied.chmod(0o700))
        else:
            user = subprocess.check_output(["whoami"], text=True).strip()
            for path in (file, denied):
                subprocess.run(["icacls", str(path), "/deny", f"{user}:(RD)"], check=True, capture_output=True)
            def restore():
                for path in (file, denied):
                    subprocess.run(["icacls", str(path), "/remove:d", user], check=True, capture_output=True)
        try:
            for command, tail in commands:
                for path in (file, denied):
                    j = jrun("OS顶层权限-"+command+"-"+path.name, [command, path, *tail], 5)
                    check(j["error"]["code"] == "permission_denied")
                j = jrun("OS深层权限-"+command, [command, root, *tail], 1)
                check(j["error"]["code"] == "partial_failure")
                failures = [f for f in j["result"]["files"] if not f["ok"]]
                check(len(failures) == 2 and all(f["error"]["code"] == "partial_failure" for f in failures))
                if command != "find":
                    check(any(f["ok"] and f["path"].endswith("/ok") for f in j["result"]["files"]))
                run("OS权限人类轨-"+command, [command, root, *tail], 1)
        finally:
            restore()
        if os.name == "posix":
            fifo = root/"pipe"; os.mkfifo(fifo)
            sock = socket.socket(socket.AF_UNIX); sock.bind(str(root/"socket"))
            try:
                for path in (fifo, root/"socket"):
                    link = root/"special-link"; link.symlink_to(path)
                    try:
                        for command, tail in commands:
                            for item in (path, link):
                                j = jrun("OS特殊文件-"+command+"-"+item.name, [command, item, *tail], 1)
                                check(j["error"]["code"] == "io_error")
                    finally:
                        link.unlink()
            finally:
                sock.close()
            import resource
            def limit():
                resource.setrlimit(resource.RLIMIT_FSIZE, (1, 1))
                signal.signal(signal.SIGXFSZ, signal.SIG_IGN)
            target = root/"limit.txt"; target.write_bytes(b"AA")
            for backup in (False, True):
                bak = Path(str(target)+".bak")
                if backup:
                    bak.unlink()
                else:
                    bak.write_bytes(b"KEEP")
                j = jrun("OS关闭失败-"+str(backup), ["convert", target, "--from", "utf-8", "--to", "utf-8-bom", *(["--backup"] if backup else [])], 1, preexec_fn=limit)
                check(j["error"]["code"] == "io_error" and target.read_bytes() == b"AA")
                check(not bak.exists() if backup else bak.read_bytes() == b"KEEP")
                check(not Path(str(target)+".encx.tmp").exists() and not Path(str(bak)+".encx.tmp").exists())
        else:
            # 真实 Windows 共享句柄拒绝替换：允许读写，拒绝 delete。
            import ctypes.wintypes as wt
            kernel = ctypes.WinDLL("kernel32", use_last_error=True)
            kernel.CreateFileW.argtypes = [wt.LPCWSTR, wt.DWORD, wt.DWORD, wt.LPVOID, wt.DWORD, wt.DWORD, wt.HANDLE]
            kernel.CreateFileW.restype = wt.HANDLE
            kernel.CloseHandle.argtypes = [wt.HANDLE]
            target = root/"locked.txt"; target.write_bytes(b"A")
            handle = kernel.CreateFileW(str(target), 0x80000000, 3, None, 3, 0, None)
            check(handle != wt.HANDLE(-1).value)
            try:
                j = jrun("OS共享锁替换失败", ["convert", target, "--from", "utf-8", "--to", "utf-8-bom"], 1)
                check(j["error"]["code"] == "io_error" and target.read_bytes() == b"A")
                check(not Path(str(target)+".encx.tmp").exists())
            finally:
                kernel.CloseHandle(handle)



def artifacts():
    for shell in ("bash", "zsh", "pwsh"):
        p = run("补全工件-"+shell, ["completion", shell])
        check(not p.stdout.startswith(b"\xef\xbb\xbf") and b"\r" not in p.stdout)
        (logs / ("completion."+shell)).write_bytes(p.stdout)
    p = run("man工件", ["man"])
    check(not p.stdout.startswith(b"\xef\xbb\xbf") and b"\r" not in p.stdout)
    (logs / "encx.1").write_bytes(p.stdout)
    with tempfile.TemporaryDirectory(prefix="encx-pwsh-consume-") as temp:
        for script, extra in ((repo/"scripts/tests/encx-completion.ps1", []),
                              (repo/"xutils-cpp/tests/encx/pwsh_path_completion.ps1", [])):
            cmd = ["pwsh", "-NoProfile", "-NonInteractive", "-File", str(script), "-Encx", str(exe), "-Dir", temp, *extra]
            p = subprocess.run(cmd, capture_output=True, timeout=45)
            records.append(dict(label="pwsh真实消费-"+script.name, command=cmd, exit_code=p.returncode,
                                stdout_base64=base64.b64encode(p.stdout).decode(), stderr_base64=base64.b64encode(p.stderr).decode(),
                                status="passed" if p.returncode == 0 else "failed"))
            check(p.returncode == 0, repr(p.stderr))
    for argv in (["completion"], ["completion", "fish"], ["man", "extra"],
                 ["completion", "bash", "--json"], ["--json", "man"],
                 ["completion", "bash", "--backup"]):
        p = run("工件错误路由-"+str(argv), argv, 2)
        check(not p.stdout and p.stderr)
    for command in ("inspect", "find"):
        jrun("数据路径保路由-"+command, [command, "man", "completion"], 4)


def injected_boundaries():
    check(args.fault_library and args.fault_library.exists(), "Linux 必须提供受控故障库")
    with tempfile.TemporaryDirectory(prefix="encx-injected-") as temp:
        root = Path(temp)
        target = root/"target.txt"; target.write_bytes(b"AA")
        env = os.environ.copy(); env["LD_PRELOAD"] = str(args.fault_library.resolve())
        env["ENCX_TEST_RENAME_DEST"] = str(target)
        j = jrun("注入rename拒绝保目标", ["convert", target, "--from", "utf-8", "--to", "utf-8-bom"], 1, env=env)
        check(j["error"]["code"] == "io_error" and target.read_bytes() == b"AA")
        check(not Path(str(target)+".encx.tmp").exists())
        env.pop("ENCX_TEST_RENAME_DEST")
        env["ENCX_TEST_READ_TARGET"] = str(target)
        for command, tail in (("inspect", []), ("find", []), ("convert", ["--to", "utf-8-bom"]),
                              ("newline", ["--to", "crlf"])):
            j = jrun("注入打开后read失败-"+command, [command, target, *tail], 1, env=env)
            check(j["error"]["code"] == "io_error" and target.read_bytes() == b"AA")

for name, action in (("全部帮助例", examples), ("严格编码矩阵", codec_matrix),
                     ("名称与检测白名单", names_and_detection), ("自建文件与双轨安全", files_and_output),
                     ("真实OS边界", os_boundaries), ("工件与pwsh真实消费", artifacts)):
    group(name, action)
if os.name == "posix":
    group("受控故障注入（独立于真实OS）", injected_boundaries)
sys.exit(1 if any(g["status"] != "passed" for g in groups) else 0)
