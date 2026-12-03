"""按逐文件白名单导出文本验收证据，或脱离原仓库独立校验证据包。"""

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import sys
import tempfile
import zipfile

MAX_FILE = 32 * 1024 * 1024
MAX_TOTAL = 128 * 1024 * 1024
MAX_FILES = 1022
INDEX = "证据索引.json"
README = "阅读说明.txt"
FORMAT = "xutils-evidence-1"
TASK_FORMAT = "xutils-evidence-2"
NOTICE = ("先阅读证据索引.json，再按 files 中的 name 打开包内文件。\n"
          "source 是选定根目录内的相对来源；sourceCommit 和 platform 由选取者声明。\n"
          "原文件逐字节保留；哈希只证明包内一致性，不证明来源身份或测试已通过。\n"
          "仅包含白名单中的有限证据；scope 和 boundaries 说明覆盖与未覆盖范围。\n"
          "校验不执行包内内容，不需要 Git、原始目录或原机器绝对路径。\n")
SECRET_KEYS = {"token", "password", "passwd", "secret", "apikey", "api_key",
               "api-key", "access_token", "access-token", "refresh_token", "refresh-token",
               "authorization", "client_secret", "client-secret"}
SECRET_PATTERN = re.compile(
    r"-----BEGIN (?:[A-Z0-9 ]+ )?PRIVATE KEY-----|\bBearer\s+\S+|"
    r"\b(?:gh[pousr]_[A-Za-z0-9_]{16,}|github_pat_[A-Za-z0-9_]{16,}|"
    r"AKIA[A-Z0-9]{16}|sk-[A-Za-z0-9_-]{16,})|"
    r"\b(?:token|password|passwd|secret|api[_-]?key|authorization|client[_-]?secret)"
    r"\s*[:=]\s*[\"']?[^\s\"',;}]+|https?://[^/\s:@]+:[^/\s@]+@", re.I)
PRIVATE_PATH = re.compile(r"(?<![A-Za-z0-9_])[A-Za-z]:[\\/]|\\\\|file:/+|(?:^|[\s\"'`=([{])/(?!/)[^\s]", re.I)


def fail():
    # 错误不得回显可能携带秘密的路径、字段值或解析器异常。
    raise ValueError("证据不符合归档要求")


def read_json(data):
    def unique(pairs):
        result = {}
        for key, value in pairs:
            if key in result:
                fail()
            result[key] = value
        return result
    return json.loads(data, object_pairs_hook=unique)


def secret_values(value):
    result = []
    if isinstance(value, dict):
        for key, item in value.items():
            if key.lower() in SECRET_KEYS and item not in (None, "", False, [], {}):
                # 非字符串字段也属于敏感字段；嵌套值不能绕过 JSON 检查。
                result.append(str(item))
            result.extend(secret_values(item))
    elif isinstance(value, list):
        for item in value:
            result.extend(secret_values(item))
    return result


def inspect_text(data, known=()):
    text = data.decode("utf-16") if data.startswith((b"\xff\xfe", b"\xfe\xff")) else data.decode("utf-8-sig")
    if "\x00" in text or any(value in text for value in known) or SECRET_PATTERN.search(text) or PRIVATE_PATH.search(text):
        fail()
    # JSON 转义不能隐藏敏感字段、绝对路径或已知运行态秘密。
    try:
        value = read_json(text)
    except json.JSONDecodeError:
        return
    if secret_values(value):
        fail()
    def walk(item):
        if isinstance(item, str):
            if PRIVATE_PATH.search(item) or SECRET_PATTERN.search(item) or any(v in item for v in known):
                fail()
        elif isinstance(item, dict):
            for key, child in item.items():
                walk(key)
                walk(child)
        elif isinstance(item, list):
            for child in item:
                walk(child)
    walk(value)


def safe_name(name):
    if not isinstance(name, str) or not name or len(name) > 240:
        fail()
    if name.startswith("/") or any(c in name for c in "\\:*?\"<>|\x00") or any(ord(c) < 32 for c in name):
        fail()
    parts = name.split("/")
    for part in parts:
        if part in ("", ".", "..") or part.endswith((".", " ")):
            fail()
        if part.lower() in (".git", ".aws", ".ssh", ".env") or re.fullmatch(r"(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\..*)?", part, re.I):
            fail()
    # 工作流身份与请求、常用凭据文件永不导出，改名也不豁免来源检查。
    if re.search(r"(?:identity|claim|ready|integrate|secret|credential|id_rsa|id_ed25519)|^state\.", parts[-1], re.I):
        fail()
    return name


def text_field(value, limit=4000):
    if not isinstance(value, str) or not value.strip() or len(value) > limit:
        fail()


def validate_plan(plan, indexed=False):
    if not isinstance(plan, dict):
        fail()
    task_format = plan.get("format") == TASK_FORMAT
    expected_keys = {"scope", "boundaries", "files"} | ({"format"} if indexed or task_format else set())
    if task_format:
        expected_keys.add("taskIds")
    if not isinstance(plan, dict) or set(plan) != expected_keys:
        fail()
    if indexed and plan["format"] not in (FORMAT, TASK_FORMAT):
        fail()
    if task_format:
        task_ids = plan["taskIds"]
        if not isinstance(task_ids, list) or not 1 <= len(task_ids) <= 100:
            fail()
        if any(not isinstance(item, str) or not re.fullmatch(r"[A-Za-z0-9._-]{1,100}", item) for item in task_ids):
            fail()
        if len(set(task_ids)) != len(task_ids):
            fail()
        used_tasks = set()
    text_field(plan["scope"])
    if not isinstance(plan["boundaries"], list) or not 1 <= len(plan["boundaries"]) <= 100:
        fail()
    for boundary in plan["boundaries"]:
        text_field(boundary)
    if not isinstance(plan["files"], list) or not 1 <= len(plan["files"]) <= MAX_FILES:
        fail()
    names = {INDEX.casefold(), README.casefold()}
    for entry in plan["files"]:
        keys = {"source", "name", "sourceCommit", "platform", "description", "taskId" if task_format else "finding"} | ({"bytes", "sha256"} if indexed else set())
        if not isinstance(entry, dict) or set(entry) != keys:
            fail()
        safe_name(entry["source"])
        name = safe_name(entry["name"]).casefold()
        if name in names or any(name.startswith(n + "/") or n.startswith(name + "/") for n in names):
            fail()
        names.add(name)
        if not isinstance(entry["sourceCommit"], str) or not re.fullmatch(r"[0-9a-f]{40}", entry["sourceCommit"]):
            fail()
        if entry["platform"] not in ("win-x64", "linux-x64", "osx-arm64", "platform-independent"):
            fail()
        if task_format:
            if not isinstance(entry["taskId"], str) or entry["taskId"] not in task_ids:
                fail()
            used_tasks.add(entry["taskId"])
        elif not isinstance(entry["finding"], str) or not re.fullmatch(r"F(?:0[1-9]|1[0-5])", entry["finding"]):
            fail()
        text_field(entry["description"])
        if indexed and (type(entry["bytes"]) is not int or not 0 <= entry["bytes"] <= MAX_FILE or
                        not isinstance(entry["sha256"], str) or not re.fullmatch(r"[0-9a-f]{64}", entry["sha256"])):
            fail()
    if task_format and used_tasks != set(task_ids):
        fail()
    inspect_text(json.dumps(plan, ensure_ascii=False).encode("utf-8"))


def no_links(path):
    absolute = Path(os.path.abspath(path))
    for current in [*reversed(absolute.parents), absolute]:
        info = current.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, "st_file_attributes", 0) & 0x400:
            fail()
    return absolute


def read_source(root, name):
    source = no_links(root / safe_name(name))
    if not source.is_relative_to(root):
        fail()
    before = source.lstat()
    if not stat.S_ISREG(before.st_mode) or before.st_size > MAX_FILE or before.st_nlink != 1:
        fail()
    fd = os.open(source, os.O_RDONLY | getattr(os, "O_NONBLOCK", 0) | getattr(os, "O_NOFOLLOW", 0) | getattr(os, "O_BINARY", 0))
    with os.fdopen(fd, "rb") as stream:
        opened = os.fstat(stream.fileno())
        if not stat.S_ISREG(opened.st_mode) or (opened.st_dev, opened.st_ino) != (before.st_dev, before.st_ino):
            fail()
        data = stream.read(MAX_FILE + 1)
        after = os.fstat(stream.fileno())
    no_links(source)
    final = source.lstat()
    for info in (opened, after, final):
        if (info.st_dev, info.st_ino, info.st_size, info.st_mtime_ns) != (before.st_dev, before.st_ino, before.st_size, before.st_mtime_ns):
            fail()
    if len(data) != before.st_size:
        fail()
    return data


def verify(path):
    with zipfile.ZipFile(path) as archive:
        infos = archive.infolist()
        if not 3 <= len(infos) <= MAX_FILES + 2 or sum(i.file_size for i in infos) > MAX_TOTAL:
            fail()
        names = []
        for info in infos:
            name = info.filename
            if name not in (INDEX, README):
                safe_name(name)
            if info.file_size > MAX_FILE or info.is_dir() or info.flag_bits & 1 or info.compress_type not in (zipfile.ZIP_STORED, zipfile.ZIP_DEFLATED):
                fail()
            if stat.S_IFMT(info.external_attr >> 16) not in (0, stat.S_IFREG):
                fail()
            names.append(name)
        if len(set(n.casefold() for n in names)) != len(names) or INDEX not in names or README not in names:
            fail()
        index = read_json(archive.read(INDEX).decode("utf-8"))
        validate_plan(index, indexed=True)
        if set(names) != {INDEX, README, *(entry["name"] for entry in index["files"])} or archive.read(README) != NOTICE.encode("utf-8"):
            fail()
        for entry in index["files"]:
            data = archive.read(entry["name"])
            if len(data) != entry["bytes"] or hashlib.sha256(data).hexdigest() != entry["sha256"]:
                fail()
            inspect_text(data)
        return index


def export(root, selection, secret_state, output):
    root = no_links(root)
    if not root.is_dir():
        fail()
    # 仅以私有状态识别已知秘密，不把状态内容、路径写入包或stdout。
    known = secret_values(read_json(secret_state.read_text(encoding="utf-8-sig"))) if secret_state else []
    plan_data = selection.read_bytes()
    inspect_text(plan_data, known)
    plan = read_json(plan_data.decode("utf-8-sig"))
    validate_plan(plan)
    payload = {}
    records = []
    total = 0
    for entry in plan["files"]:
        data = read_source(root, entry["source"])
        total += len(data)
        if total > MAX_TOTAL - 2 * 1024 * 1024:
            fail()
        inspect_text(data, known)
        payload[entry["name"]] = data
        records.append({**entry, "bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()})
    index = {"format": plan.get("format", FORMAT), "scope": plan["scope"], "boundaries": plan["boundaries"], "files": records}
    if index["format"] == TASK_FORMAT:
        index["taskIds"] = plan["taskIds"]
    payload[INDEX] = json.dumps(index, ensure_ascii=False, indent=2).encode("utf-8")
    payload[README] = NOTICE.encode("utf-8")
    output = Path(os.path.abspath(output))
    # 不建立输出目录，不覆盖已有文件；父目录和已有祖先必须无链接。
    no_links(output.parent)
    fd, temporary = tempfile.mkstemp(prefix=".xutils-evidence-", dir=output.parent)
    os.close(fd)
    try:
        with zipfile.ZipFile(temporary, "w", zipfile.ZIP_DEFLATED) as archive:
            for name, data in sorted(payload.items()):
                info = zipfile.ZipInfo(name, (2020, 1, 1, 0, 0, 0))
                info.create_system = 3
                info.external_attr = (stat.S_IFREG | 0o644) << 16
                info.compress_type = zipfile.ZIP_DEFLATED
                archive.writestr(info, data)
        verify(temporary)
        os.link(temporary, output)
    finally:
        Path(temporary).unlink(missing_ok=True)
    return index


def main():
    parser = argparse.ArgumentParser(description=__doc__, epilog="示例：python export-evidence.py export --root evidence --selection selection.json --output sample.zip\n示例：python export-evidence.py verify sample.zip", formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    create = commands.add_parser("export", help="按白名单导出，不覆盖已有包")
    for name in ("root", "selection", "output"):
        create.add_argument("--" + name, required=True, type=Path)
    create.add_argument("--secret-state", type=Path, help="可选本机私有运行态，用于拦截其已知秘密值")
    check = commands.add_parser("verify", help="只读独立验包，不提取或执行内容")
    check.add_argument("package", type=Path)
    args = parser.parse_args()
    try:
        index = verify(args.package) if args.command == "verify" else export(args.root, args.selection, args.secret_state, args.output)
    except (OSError, ValueError, KeyError, TypeError, RecursionError, RuntimeError, zipfile.BadZipFile, NotImplementedError):
        parser.exit(1, "证据导出或校验失败：请检查白名单、来源、完整性及隐私；未回显原输入。\n")
    print(json.dumps({"verified": True, "files": len(index["files"])}))


if __name__ == "__main__":
    main()
