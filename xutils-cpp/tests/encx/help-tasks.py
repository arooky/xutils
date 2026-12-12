"""从实际帮助提取示例，逐条在专属夹具运行；不使用仓库工作文件。"""
import argparse
import hashlib
import json
from pathlib import Path
import shlex
import subprocess

parser = argparse.ArgumentParser()
parser.add_argument("--exe", required=True)
parser.add_argument("--out", required=True)
args = parser.parse_args()
exe = Path(args.exe).resolve()
root = Path(args.out).resolve()
if root.exists():
    raise SystemExit("拒绝覆盖已有证据目录")
root.mkdir(parents=True)
records = []
original = b"hello\r\n"
for command in [None, "inspect", "find", "convert", "newline", "completion", "man"]:
    help_args = ([command] if command else []) + ["--help"]
    help_result = subprocess.run([str(exe), *help_args], capture_output=True, timeout=10)
    text = help_result.stdout.decode("utf-8", errors="strict")
    name = command or "root"
    (root / (name + "-help.txt")).write_bytes(help_result.stdout)
    examples = []
    in_examples = False
    for line in text.splitlines():
        if line.startswith("示例"):
            in_examples = True
            continue
        if in_examples and line.startswith("  encx "):
            examples.append(line.strip())
        elif in_examples and examples:
            break
    records.append({"name": name + "/帮助", "passed": help_result.returncode == 0 and not help_result.stderr and len(examples) >= 2, "examples": examples})
    for i, example in enumerate(examples):
        folder = root / (name + "-" + str(i))
        folder.mkdir()
        (folder / "README.txt").write_bytes(original)
        (folder / "paths.bin").write_bytes(b"README.txt\0")
        (folder / "src").mkdir()
        (folder / "src/a.txt").write_bytes(original)
        words = shlex.split(example)[1:]
        redirect = None
        if ">" in words:
            at = words.index(">")
            assert words[at:] == [">", "encx.1"]
            redirect = folder / words[at + 1]
            words = words[:at]
        result = subprocess.run([str(exe), *words], input=original, capture_output=True, cwd=folder, timeout=10)
        if redirect:
            with redirect.open("xb") as stream:
                stream.write(result.stdout)
        expected = original
        if command == "convert" and "--dry-run" not in words:
            expected = b"\xef\xbb\xbf" + original
        if command == "newline" and "--dry-run" not in words:
            expected = b"hello\n"
        unchanged_or_expected = (folder / "README.txt").read_bytes() == expected
        backup = folder / "README.txt.bak"
        backup_ok = backup.read_bytes() == original if "--backup" in words else not backup.exists()
        passed = result.returncode == 0 and unchanged_or_expected and backup_ok
        if command == "man":
            passed = passed and result.stdout.startswith(b".TH ENCX")
        if command == "completion":
            passed = passed and bool(result.stdout) and not result.stderr
        records.append({"name": name + "/" + str(i), "command": example, "exit": result.returncode, "stderr": result.stderr.decode("utf-8"), "passed": passed, "file_content_ok": unchanged_or_expected, "backup_ok": backup_ok})
        (folder / "stdout.bin").write_bytes(result.stdout)
summary = {"artifact": str(exe), "sha256": hashlib.sha256(exe.read_bytes()).hexdigest(), "passed": sum(x["passed"] for x in records), "failed": sum(not x["passed"] for x in records), "records": records}
with (root / "summary.json").open("x", encoding="utf-8") as stream:
    json.dump(summary, stream, ensure_ascii=False, indent=2)
print(summary["passed"], "通过", summary["failed"], "失败")
raise SystemExit(1 if summary["failed"] else 0)
