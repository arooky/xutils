"""明确备份 master 与全部本地标签，或离源核验标准 Git bundle。"""

import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import stat
import subprocess
import tempfile

FORMAT = "xutils-source-backup-1"
MANIFEST = "源码清单.json"
BUNDLE = "source.bundle"
README = "恢复说明.txt"
NOTICE = """本目录是本地可迁移源码备份，不是异机灾备或产品二进制分发包。
只包含清单中的 master 快照及本地标签，不包含私有任务分支、运行态、配置或凭据。
先通过可信渠道取得清单和 bundle 的 SHA256，再用可信版本 source-backup.py 验证：
python source-backup.py verify --backup <本目录>
恢复到全新目录：git clone --branch master <本目录中的 source.bundle> <新目录>
进入新目录后：python scripts/version-index.py --repo . --ref master --scope full --output index.json
标准 Git clone 会恢复全部标签，保留附注标签对象和历史轻量标签类型。
有限证据 ZIP 另用可信版本 export-evidence.py verify <包名>，不需要原仓库或运行态。
缺 runtime 只能证明新 clone 没有本机运行态，不能据此推断原任务清理或无人执行。
哈希及对象一致只证明传递完整性，不认证签发者、产品重测或公开发布。
"""


def fail():
    raise ValueError("备份不符合完整性要求")


def git(repo, *args, data=None):
    result = subprocess.run(["git", "-C", str(repo), *args], input=data,
                            capture_output=True, timeout=180)
    if result.returncode:
        fail()
    return result.stdout.decode("utf-8").strip()


def no_links(path):
    absolute = Path(os.path.abspath(path))
    for current in [*reversed(absolute.parents), absolute]:
        info = current.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 0x400:
            fail()
    return absolute


def regular(path, max_bytes):
    path = no_links(path)
    info = path.stat()
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1 or info.st_size > max_bytes:
        fail()
    return path


def digest(path):
    value = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            value.update(chunk)
    return value.hexdigest()


def refs(repo):
    result = []
    listing = git(repo, "for-each-ref", "--format=%(refname)%09%(objectname)%09%(objecttype)%09%(*objectname)%09%(*objecttype)",
                  "refs/heads/master", "refs/tags/")
    for line in listing.splitlines():
        name, oid, kind, peeled, peeled_kind = (line.split("\t") + ["", ""])[:5]
        if name != "refs/heads/master" and not name.startswith("refs/tags/"):
            continue
        if kind != "tag":
            peeled, peeled_kind = oid, kind
        elif peeled_kind == "tag":
            peeled = git(repo, "rev-parse", "--verify", name + "^{}")
            peeled_kind = git(repo, "cat-file", "-t", peeled)
        result.append({"ref": name, "object": oid, "type": kind,
                       "peeled": peeled, "peeledType": peeled_kind})
    if not any(entry["ref"] == "refs/heads/master" for entry in result):
        fail()
    return result


def read_manifest(path):
    def unique(pairs):
        value = {}
        for key, child in pairs:
            if key in value:
                fail()
            value[key] = child
        return value
    manifest = json.loads(regular(path, 4 * 1024 * 1024).read_text(encoding="utf-8"), object_pairs_hook=unique)
    if not isinstance(manifest, dict) or set(manifest) != {"format", "capturedAt", "masterCommit", "refs", "bundle", "readmeSha256"}:
        fail()
    if manifest["format"] != FORMAT or not isinstance(manifest["capturedAt"], str):
        fail()
    datetime.fromisoformat(manifest["capturedAt"])
    if not isinstance(manifest["masterCommit"], str) or not re.fullmatch(r"[0-9a-f]{40}", manifest["masterCommit"]):
        fail()
    bundle = manifest["bundle"]
    if not isinstance(bundle, dict) or set(bundle) != {"file", "bytes", "sha256"} or bundle["file"] != BUNDLE:
        fail()
    if type(bundle["bytes"]) is not int or not 0 < bundle["bytes"] <= 16 * 1024**3:
        fail()
    for value in (bundle["sha256"], manifest["readmeSha256"]):
        if not isinstance(value, str) or not re.fullmatch(r"[0-9a-f]{64}", value):
            fail()
    if not isinstance(manifest["refs"], list) or not 1 <= len(manifest["refs"]) <= 100000:
        fail()
    names = []
    for entry in manifest["refs"]:
        if not isinstance(entry, dict) or set(entry) != {"ref", "object", "type", "peeled", "peeledType"}:
            fail()
        name = entry["ref"]
        if not isinstance(name, str) or not (name == "refs/heads/master" or name.startswith("refs/tags/")):
            fail()
        for key in ("object", "peeled"):
            if not isinstance(entry[key], str) or not re.fullmatch(r"[0-9a-f]{40}", entry[key]):
                fail()
        if entry["type"] not in ("commit", "tag") or entry["peeledType"] != "commit":
            fail()
        if entry["type"] == "commit" and entry["object"] != entry["peeled"]:
            fail()
        names.append(name)
    if names != sorted(set(names)) or names.count("refs/heads/master") != 1:
        fail()
    master = next(entry for entry in manifest["refs"] if entry["ref"] == "refs/heads/master")
    if master["type"] != "commit" or master["object"] != manifest["masterCommit"]:
        fail()
    return manifest


def verify(backup):
    backup = no_links(backup)
    if set(item.name for item in backup.iterdir()) != {MANIFEST, BUNDLE, README}:
        fail()
    manifest = read_manifest(backup / MANIFEST)
    bundle = regular(backup / BUNDLE, 16 * 1024**3)
    readme = regular(backup / README, 32 * 1024)
    if bundle.stat().st_size != manifest["bundle"]["bytes"] or digest(bundle) != manifest["bundle"]["sha256"]:
        fail()
    if readme.read_bytes() != NOTICE.encode("utf-8") or digest(readme) != manifest["readmeSha256"]:
        fail()
    # 验包只依赖复制出来的目录；全新 bare 库没有原对象、alternates 或 runtime。
    with tempfile.TemporaryDirectory(prefix="xutils-bundle-verify-") as temporary:
        bare = Path(temporary) / "restored.git"
        bare.mkdir()
        git(bare, "init", "--bare", "--quiet")
        git(bare, "bundle", "verify", str(bundle))
        listed = git(bare, "bundle", "list-heads", str(bundle)).splitlines()
        expected = sorted(entry["object"] + " " + entry["ref"] for entry in manifest["refs"])
        if sorted(listed) != expected:
            fail()
        git(bare, "fetch", "--quiet", "--no-tags", "--stdin", str(bundle),
            data=("\n".join(entry["ref"] + ":" + entry["ref"] for entry in manifest["refs"]) + "\n").encode("utf-8"))
        if refs(bare) != manifest["refs"]:
            fail()
        git(bare, "fsck", "--full", "--no-reflogs")
    return manifest


def create(repo, output):
    repo = no_links(repo)
    output = Path(os.path.abspath(output))
    no_links(output.parent)
    if output.exists():
        fail()
    selected = refs(repo)
    # 只给 bundle 明确 refs，不使用 --all/HEAD，不收集运行态、配置和任务分支。
    with tempfile.TemporaryDirectory(prefix=".xutils-bundle-", dir=output.parent) as temporary:
        temporary = Path(temporary)
        bundle = temporary / BUNDLE
        git(repo, "bundle", "create", str(bundle), "--stdin",
            data=("\n".join(entry["ref"] for entry in selected) + "\n").encode("utf-8"))
        if refs(repo) != selected:
            fail()
        (temporary / README).write_bytes(NOTICE.encode("utf-8"))
        manifest = {"format": FORMAT, "capturedAt": datetime.now(timezone.utc).isoformat(),
                    "masterCommit": next(entry["object"] for entry in selected if entry["ref"] == "refs/heads/master"),
                    "refs": selected, "bundle": {"file": BUNDLE, "bytes": bundle.stat().st_size, "sha256": digest(bundle)},
                    "readmeSha256": digest(temporary / README)}
        (temporary / MANIFEST).write_text(json.dumps(manifest, ensure_ascii=False, indent=2) + "\n", encoding="utf-8", newline="\n")
        verify(temporary)
        output.mkdir()  # 独占创建，绝不覆盖已存在目录（含空目录）。
        try:
            for name in (MANIFEST, BUNDLE, README):
                shutil.copyfile(temporary / name, output / name)
            verify(output)
        except BaseException:
            shutil.rmtree(output)
            raise
    return manifest


def main():
    parser = argparse.ArgumentParser(description=__doc__, epilog="示例：python source-backup.py create --repo . --output backup\n示例：python source-backup.py verify --backup backup", formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    creator = commands.add_parser("create", help="创建新目录，仅备份 master 和全部本地标签")
    creator.add_argument("--repo", required=True, type=Path)
    creator.add_argument("--output", required=True, type=Path)
    checker = commands.add_parser("verify", help="在临时空库中离源校验 bundle 与身份清单")
    checker.add_argument("--backup", required=True, type=Path)
    args = parser.parse_args()
    try:
        manifest = create(args.repo, args.output) if args.command == "create" else verify(args.backup)
    except (OSError, ValueError, KeyError, TypeError, RuntimeError, subprocess.SubprocessError):
        parser.exit(1, "源码备份或核验失败：请检查路径、引用、对象和完整性；未回显原输入。\n")
    print(json.dumps({"verified": True, "masterCommit": manifest["masterCommit"],
                      "tags": len(manifest["refs"]) - 1, "bundleSha256": manifest["bundle"]["sha256"]}))


if __name__ == "__main__":
    main()
