"""校验发行附件和解压内容。只在校验全部通过后运行本机程序。"""
import io
import os
from pathlib import Path
import re
import stat
import subprocess
import tarfile
import tempfile
import zipfile

import ci

p = ci.p
portable = ci.module("portable-release")


def asset_names(version):
    return {"linux-x64": f"xutils-{version}-linux-x64.tar.gz",
            "win-x64": f"xutils-{version}-windows-x64.zip"}


def read_manifest(root, rid):
    """检查已解压的公开格式。补发渠道时不会依赖当前主分支的工具版本。"""
    root = p.no_links(root)
    doc = p.loads(p.no_links(root / "versions.json").read_bytes())
    rows = doc["tools"]
    if rid not in p.PLATFORMS or doc["platform"] != rid or not rows or set(doc) != {"platform", "tools"}:
        raise ValueError("平台或工具清单不符")
    tools = set()
    binaries = set()
    for row in rows:
        tool = row["tool"]
        exe = tool + (".exe" if rid == "win-x64" else "")
        if (set(row) != {"tool", "version", "path", "sha256", "sourceCommit"}
                or tool in tools or not re.fullmatch("[a-z][a-z0-9]{1,30}", tool)
                or not re.fullmatch(p.SEMVER, row["version"]) or row["path"] != "bin/" + exe
                or not re.fullmatch("[a-f0-9]{40}", row["sourceCommit"])
                or p.sha(p.no_links(root / row["path"]).read_bytes()) != row["sha256"]):
            raise ValueError(f"程序身份、版本或摘要不符 {tool}")
        tools.add(tool)
        binaries.add(exe)
        materials = p.no_links(root / "materials" / tool)
        deps = p.loads(p.no_links(materials / "dependencies.json").read_bytes())
        if rid == "linux-x64":
            portable.binary.check_ubuntu_2404(tool, deps["symbolVersions"])
        else:
            licenses = p.loads(p.no_links(materials / "third-party.json").read_bytes())
            imports = {item["library"].lower() for item in deps.get("imports", [])}
            dlls = {name: p.no_links(root / "bin" / name).read_bytes()
                    for name in imports & p.CPP_DLL.get(tool, {}).keys()}
            p.runtime_bindings(tool, deps, licenses, dlls)
            binaries.update(dlls)
    if len({row["sourceCommit"] for row in rows}) != 1:
        raise ValueError("包内混合了多个源码提交")
    if binaries != {path.name for path in (root / "bin").iterdir()}:
        raise ValueError("程序或运行库清单不完整")
    return doc


def materials(root, row, rid):
    """读取单品所需的全部材料，拒绝遗漏、夹带或许可原件变化。"""
    tool = row["tool"]
    folder = p.no_links(root / "materials" / tool)
    files = {"dependencies.json", "third-party.json"}
    licenses = p.loads(p.no_links(folder / "third-party.json").read_bytes())
    if not licenses:
        raise ValueError(f"{tool} 缺少第三方许可")
    for entry in licenses:
        if not re.fullmatch(r"licenses/[a-zA-Z0-9._-]+\.txt", entry["file"]):
            raise ValueError("无效的许可路径")
        files.add(entry["file"])
    if rid == "win-x64" and tool == "encx":
        deps = p.loads(p.no_links(folder / "dependencies.json").read_bytes())
        dynamic = any(i["library"].lower() == "iconv-2.dll" for i in deps.get("imports", []))
        files |= (p.DYNAMIC_RELINK if dynamic else p.RELINK) - {"relink/project-source.tar.gz"}
    paths = list(folder.rglob("*"))
    if (any(path.is_symlink() for path in paths)
            or {path.relative_to(folder).as_posix() for path in paths if path.is_file()} != files):
        raise ValueError(f"{tool} 许可或重链材料不全或包含未声明文件")
    result = {name: (folder / name).read_bytes() for name in files}
    if any(p.sha(result[entry["file"]]) != entry["sha256"] for entry in licenses):
        raise ValueError(f"{tool} 许可原件哈希不符")
    return result


def check_payload(root, rid):
    doc = read_manifest(root, rid)
    if {path.name for path in root.iterdir()} != {"bin", "materials", "versions.json", "LICENSE", "README.zh-CN.md"}:
        raise ValueError("套件缺少必要文件或包含未声明文件")
    if {path.name for path in (root / "materials").iterdir()} != {r["tool"] for r in doc["tools"]}:
        raise ValueError("套件材料目录与工具清单不符")
    readme = p.no_links(root / "README.zh-CN.md").read_bytes()
    if readme.splitlines() != (ci.ROOT / f"docs/distribution/portable-{rid}.md").read_bytes().splitlines():
        raise ValueError("套件说明与对应平台不符")
    trusted = (ci.ROOT / "LICENSE").read_bytes()
    license_data = p.no_links(root / "LICENSE").read_bytes()
    for row in doc["tools"]:
        payload = materials(root, row, rid)
        payload["LICENSE"] = license_data
        portable.check_licenses(row, payload, trusted)
    return doc


def unpack(raw, rid, root):
    names = set()

    def save(name, data):
        key = p.safe_name(name).casefold()
        if key in names or not 0 < len(data) <= p.LIMIT:
            raise ValueError("发行文件重复、为空或过大")
        names.add(key)
        path = root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        with path.open("xb") as stream:
            stream.write(data)
        if name.startswith("bin/") and rid == "linux-x64":
            path.chmod(0o755)

    if rid == "win-x64":
        with zipfile.ZipFile(io.BytesIO(raw)) as archive:
            entries = archive.infolist()
            # 正式 ZIP 从第一条文件记录开始，以无注释的 22 字节目录结束记录收尾。
            if not entries or entries[0].header_offset != 0 or archive.comment or raw[-22:-18] != b"PK\x05\x06":
                raise ValueError("ZIP 前后存在额外内容或结构无效")
            for entry in entries:
                mode = 0o755 if entry.filename.endswith(".exe") else 0o644
                if (entry.filename != entry.orig_filename or not 0 < entry.file_size <= p.LIMIT
                        or entry.flag_bits & 1 or entry.extra or entry.comment or entry.create_system != 3
                        or entry.external_attr >> 16 != (stat.S_IFREG | mode)):
                    raise ValueError("非法 ZIP 成员")
                save(entry.filename, archive.read(entry))
    else:
        with tarfile.open(fileobj=io.BytesIO(raw), mode="r:gz") as archive:
            for entry in archive:
                mode = 0o755 if entry.name.startswith("bin/") else 0o644
                if not entry.isreg() or not 0 < entry.size <= p.LIMIT or entry.mode != mode:
                    raise ValueError("非法 tar 成员")
                save(entry.name, archive.extractfile(entry).read())


def probe(root, tools):
    cwd = root/'empty'
    cwd.mkdir()
    # 不向程序转交宿主的凭据、语言运行时或动态加载配置。
    env = {key: os.environ[key] for key in ('SystemRoot', 'WINDIR', 'LANG', 'LC_ALL') if key in os.environ}
    env.update(PATH=str(cwd), HOME=str(root), USERPROFILE=str(root), TMP=str(root), TEMP=str(root), TMPDIR=str(root))
    for row in tools:
        exe = root/row['path']
        for flag in ('--version', '--help'):
            result = subprocess.run([str(exe), flag], input=b'', capture_output=True, cwd=cwd, env=env, timeout=20)
            text = result.stdout.decode('utf-8-sig').strip()
            if result.returncode or not text or (flag == '--version' and text != row['tool'] + ' ' + row['version']):
                # 只附带动态链接器的版本标识，不把路径、终端转义或整个环境写入日志。
                err = (result.stderr or b'').decode('utf-8', errors='replace')
                missing = sorted(set(re.findall(r'\b(?:GLIBCXX|GLIBC|CXXABI)_[0-9]+(?:\.[0-9]+)+\b', err)))
                detail = '，动态链接器报告 ' + ', '.join(missing[:12]) if missing else ''
                raise ValueError(f"{row['tool']} {flag} 验收失败，退出码 {result.returncode}{detail}")


def verify(directory, sums_sha256, *, smoke=False, expected_commit=None, expected_tools=None):
    directory = p.no_links(directory)
    sums = p.no_links(directory / "SHA256SUMS").read_bytes()
    if p.sha(sums) != sums_sha256:
        raise ValueError("SHA256SUMS 与已核对的摘要不符")
    match = re.fullmatch(r"xutils-([0-9.]+)-windows-x64\.zip", next(
        (f.name for f in directory.iterdir() if f.suffix == ".zip"), ""))
    if not match:
        raise ValueError("缺少正式 Windows 套件")
    version = match[1]
    names = asset_names(version)
    if {f.name for f in directory.iterdir()} != {*names.values(), "SHA256SUMS"}:
        raise ValueError("发行目录必须恰好包含两个平台的套件和 SHA256SUMS")
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp).resolve()
        manifests = {}
        lines = []
        for rid, name in names.items():
            raw = p.no_links(directory / name).read_bytes()
            line = f"{p.sha(raw)}  {name}\n".encode()
            if line not in sums.splitlines(keepends=True):
                raise ValueError("发行附件摘要不符 " + name)
            lines.append(line)
            unpack(raw, rid, root / rid)
            rows = check_payload(root / rid, rid)["tools"]
            manifests[rid] = {r["tool"]: (r["version"], r["sourceCommit"]) for r in rows}
        if b"".join(lines) != sums or manifests["win-x64"] != manifests["linux-x64"]:
            raise ValueError("双平台版本、来源或校验清单不符")
        tools = manifests["win-x64"]
        commit = next(iter(tools.values()))[1]
        if expected_commit and commit != expected_commit:
            raise ValueError("发行包与指定提交不符")
        if expected_tools is not None and set(tools) != expected_tools:
            raise ValueError("附件未完整覆盖本次发行的工具集合")
        if smoke:
            rid = p.current_platform()
            probe(root / rid, p.loads((root / rid / "versions.json").read_bytes())["tools"])
    return dict(version=version, commit=commit, tools=tools)
