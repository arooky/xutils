"""从审查后的 Windows 便携目录生成单品、Scoop bucket 和待审 WinGet 清单。"""
import importlib.util
import json
from pathlib import Path
import re
import zipfile

_spec = importlib.util.spec_from_file_location(
    "package", Path(__file__).resolve().parents[1] / "release-package.py")
pkg = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(pkg)


def asset_url(config, tool, version, suffix):
    """两个平台共用同一条套件发行记录，附件名保留工具自身的版本。"""
    repo, suite = config["repo"], config["suite_version"]
    if (not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9][A-Za-z0-9_.-]*", repo)
            or repo == config.get("source_repo") or not re.fullmatch(pkg.SEMVER, suite)
            or not re.fullmatch(r"[a-z][a-z0-9]{1,30}|xutils-all", tool)
            or not re.fullmatch(pkg.SEMVER, version) or suffix not in ("windows-x64.zip", "linux-x64.tar.gz")):
        raise ValueError("发行仓库、附件名或版本无效")
    return f"https://github.com/{repo}/releases/download/xutils-v{suite}/{tool}-{version}-{suffix}"


def _files(payload, row):
    tool = row["tool"]
    exe = f"bin/{tool}.exe"
    data = (payload / exe).read_bytes()
    if row["executable"] != exe or pkg.sha(data) != row["artifactSha256"]:
        raise ValueError(f"{tool} 与便携包可执行文件记录不符")
    # 不带整套索引哈希，防止其他产品更新导致同版单品 ZIP 变化。
    files = {exe: data, "LICENSE": (payload / "LICENSE").read_bytes(),
             "versions.json": pkg.encoded({"format": 1, "platform": "win-x64", "tools": [row]})}
    base = f"materials/{tool}"
    folder = payload / base
    materials = {"dependencies.json", "third-party.json"}
    licenses = pkg.loads((folder / "third-party.json").read_bytes())
    if not licenses or not files["LICENSE"].strip():
        raise ValueError(f"{tool} 缺少第三方许可")
    for license_row in licenses:
        name = pkg.safe_name(license_row["file"])
        if not re.fullmatch(r"licenses/[a-zA-Z0-9._-]+\.txt", name):
            raise ValueError("无效的许可路径")
        materials.add(name)
    dependencies = pkg.loads((folder / "dependencies.json").read_bytes())
    imports = {row["library"].lower() for row in dependencies.get("imports", [])}
    required = imports & pkg.CPP_DLL.get(tool, {}).keys()
    if tool == "watchfile" and "libcrypto-3-x64.dll" not in required:
        raise ValueError("watchfile 缺少必要的 OpenSSL 依赖")
    if tool == "encx":
        relink = pkg.DYNAMIC_RELINK if "iconv-2.dll" in required else pkg.RELINK
        materials |= relink - {"relink/project-source.tar.gz"}
    paths = list(folder.rglob("*"))
    if (folder.is_symlink() or any(path.is_symlink() for path in paths)
            or {p.relative_to(folder).as_posix() for p in paths if p.is_file()} != materials):
        raise ValueError(f"{tool} 许可或重链材料不全或存在未审查文件")
    for name in materials:
        files[f"{base}/{name}"] = (folder / name).read_bytes()
    for license_row in licenses:
        if pkg.sha(files[f"{base}/{license_row['file']}"]) != license_row["sha256"]:
            raise ValueError(f"{tool} 许可原件哈希不符")
    dlls = {name: (payload / "bin" / name).read_bytes() for name in required}
    pkg.runtime_bindings(tool, dependencies, licenses, dlls, row["version"])
    files.update({f"bin/{name}": data for name, data in dlls.items()})
    git_note = "请先安装 Git 并用 `git --version` 确认当前终端可以找到它。\n" if tool in ("gitrecent", "gitwhy") else ""
    files["README.zh-CN.md"] = f"""# {tool} {row['version']}（Windows x64）

核对下载包的 SHA256 后完整解压。在解压目录中运行以下 PowerShell 命令。

    .\\bin\\{tool}.exe --version
    .\\bin\\{tool}.exe --help

请保留 bin 内的 DLL。部分工具需要 Microsoft VC x64 运行库。
{git_note}系统要求、第三方来源和许可见 {base}/。项目许可见 LICENSE。
versions.json 记录可执行文件和原发布包的来源及哈希。
""".encode()
    return files


def _zip(path, files):
    path.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(path, "x") as archive:
        for name, data in sorted(files.items()):
            info = zipfile.ZipInfo(pkg.safe_name(name))
            info.create_system = 3
            info.external_attr = (0o100755 if name.endswith(".exe") else 0o100644) << 16
            archive.writestr(info, data, zipfile.ZIP_DEFLATED)
    return pkg.sha(path.read_bytes())


def _winget(out, config, tool, version, url, sha):
    publisher = config["publisher"]
    identifier = f"{publisher}.{tool}"
    directory = out / "winget" / "manifests" / publisher[0].lower() / publisher / tool / version
    directory.mkdir(parents=True)
    # JSON 字符串是合法的 YAML 双引号标量。数值形版本、说明中的引号等均按字符串处理。
    def quote(value):
        return json.dumps(value, ensure_ascii=False)

    manifest = f"""# 待审草稿，未提交到 WinGet
# yaml-language-server: $schema=https://aka.ms/winget-manifest.singleton.1.9.0.schema.json
PackageIdentifier: {identifier}
PackageVersion: {quote(version)}
PackageLocale: zh-CN
Publisher: {quote(publisher)}
PackageName: {quote(tool)}
PackageUrl: {quote(config["site_url"])}
License: {quote(config["license"])}
ShortDescription: {quote(config["descriptions"][tool])}
InstallerType: zip
NestedInstallerType: portable
NestedInstallerFiles:
  - RelativeFilePath: bin\\{tool}.exe
    PortableCommandAlias: {tool}
Installers:
  - Architecture: x64
    InstallerUrl: {quote(url)}
    InstallerSha256: {quote(sha.upper())}
ManifestType: singleton
ManifestVersion: 1.9.0
"""
    (directory / f"{identifier}.yaml").write_bytes(manifest.encode())


def generate(payload: Path, out: Path, config: dict) -> None:
    """只生成离线文件。调用者负责校验来源、解包、审查载荷及原子发布。"""
    index = pkg.loads((payload / "versions.json").read_bytes())
    tools = index["tools"]
    if index.get("format") != 1 or index["platform"] != "win-x64" or not tools:
        raise ValueError("期望非空 Windows x64 便携包")
    if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9-]*", config["publisher"]):
        raise ValueError("无效的 WinGet 发布者标识")
    if not re.fullmatch(r"https://[A-Za-z0-9.-]+(?::[0-9]+)?(?:/[\w.-]+)*", config["site_url"]):
        raise ValueError("无效的下载站点地址")
    if not re.fullmatch(pkg.SEMVER, config["suite_version"]):
        raise ValueError("无效的套装版本")
    names = set()
    for row in tools:
        tool = pkg.safe_name(row["tool"])
        if (not re.fullmatch("[a-z][a-z0-9]{1,30}", tool) or tool in names
                or not re.fullmatch(pkg.SEMVER, row["version"])):
            raise ValueError("无效或重复的工具记录")
        names.add(tool)
    if names != set(config["descriptions"]):
        raise ValueError("工具集合与发布清单不符")
    bucket = out / "repo" / "bucket"
    bucket.mkdir(parents=True, exist_ok=True)

    def emit(tool, version, description, files, **extra):
        relative = f"downloads/{tool}/{version}/windows-x64.zip"
        sha = _zip(out / "site" / relative, files)
        url = asset_url(config, tool, version, "windows-x64.zip")
        manifest = {"version": version, "description": description,
                    "homepage": config["site_url"], "license": config["license"],
                    "architecture": {"64bit": {"url": url, "hash": sha}}, **extra}
        with (bucket / f"{tool}.json").open("xb") as stream:
            stream.write(pkg.encoded(manifest) + b"\n")
        return url, sha

    for row in tools:
        tool, version = row["tool"], row["version"]
        url, sha = emit(tool, version, config["descriptions"][tool], _files(payload, row),
                        bin=f"bin\\{tool}.exe")
        _winget(out, config, tool, version, url, sha)
    # 依赖式元包不拥有任何 shim。单品与套装按任意顺序安装都只由单品管理命令入口。
    note = "卸载 xutils-all 会保留各工具。升级与卸载请分别指定所需工具。"
    emit("xutils-all", config["suite_version"], f"xutils 的 {len(names)} 个命令行工具",
         {"LICENSE": (payload / "LICENSE").read_bytes(),
          "README.zh-CN.md": (note + "\n\n" + "\n".join(sorted(names)) + "\n").encode()},
         depends=[f"xutils/{name}" for name in sorted(names)], notes=note)
