"""验收显式 smoke 只定位选中的 Logx，缺少该产物必须失败。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", required=True)
    parser.add_argument("--binary", required=True)
    parser.add_argument("--run", required=True)
    args = parser.parse_args()
    repo, binary, run = (Path(value).resolve() for value in (args.repo, args.binary, args.run))
    run.mkdir(parents=True, exist_ok=False)
    only, missing = run / "only-logx", run / "missing-logx"
    only.mkdir()
    missing.mkdir()
    copy = only / ("logx.exe" if os.name == "nt" else "logx")
    shutil.copy2(binary, copy)
    digest = hashlib.sha256(binary.read_bytes()).hexdigest()
    assert hashlib.sha256(copy.read_bytes()).hexdigest() == digest
    assert list(only.iterdir()) == [copy]
    sha = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=repo, text=True).strip()
    cases = []
    for name, root in [("only-logx", only), ("missing-logx", missing)]:
        target = run / ("smoke-report.json" if name == "only-logx" else "missing-report.json")
        command = ["pwsh", "-NoProfile", "-File", str(repo / "scripts/smoke.ps1"),
                   "-Tool", "logx", "-BinariesRoot", str(root), "-Json", "-ReportPath", str(target)]
        result = subprocess.run(command, cwd=repo, capture_output=True, timeout=60)
        (run / (name + ".stdout")).write_bytes(result.stdout)
        (run / (name + ".stderr")).write_bytes(result.stderr)
        cases.append({"name": name, "sha": sha, "cwd": str(repo), "command": command,
                      "exitCode": result.returncode, "binarySha256": digest})
        (run / "commands.json").write_text(json.dumps(cases, ensure_ascii=False, indent=2), encoding="utf-8")
        if name == "only-logx":
            assert result.returncode == 0, result.stderr.decode("utf-8", "replace")
            report = json.loads(target.read_text(encoding="utf-8-sig"))
            assert report["summary"] == {"total": 39, "passed": 39, "failed": 0, "skipped": 0}, report["summary"]
        else:
            error = result.stderr.decode("utf-8", "replace")
            assert result.returncode != 0 and "本次显式产物缺失" in error and copy.name in error, error
    print("仅 Logx 产物：39/39；缺少 Logx：严格失败；原件与拷贝哈希一致。")


if __name__ == "__main__":
    main()
