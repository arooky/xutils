"""把核对过的两份内部候选转为发行附件和软件源。在 Linux 或 WSL 内生成。"""
import argparse
from contextlib import contextmanager
from datetime import date
import gzip
import hashlib
import html
import io
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
import tarfile
import tempfile
import tomllib
import zipfile

import ci
from channels import linux, privacy, reuse, windows

p = ci.p
verify = ci.module("verify-download")
ROOT = ci.ROOT
RELINK = "materials/encx/relink/"
TOOLS = ci.versions.TOOLS
SITE_LIMIT = 950_000_000
SCHEMA_FILES = {f"{name}-output.schema.json" for name in ("diffline", "driftx", "jsoncheck", "kvx", "logx", "sizex")}
SCHEMA_FILES.add("jsoncheck-rules.schema.json")


def configuration(version):
    conf = tomllib.loads((ROOT / "distribution.toml").read_text(encoding="utf-8"))
    owner, name = conf["repo"].split("/")
    if (not re.fullmatch(r"[a-zA-Z0-9-]+/[a-zA-Z0-9-]+", conf["repo"])
            or conf["license"] != "MIT" or not re.fullmatch(p.SEMVER, version)
            or len(version.split(".")[0]) != 4):
        raise ValueError("无效发行身份或日期，请用不补零的 年.月.日")
    date(*(int(i) for i in version.split(".")))
    groups = conf["tools"]
    descriptions = {}
    if not groups or not all(isinstance(group, dict) and group for group in groups.values()):
        raise ValueError("缺少命令分组")
    for group, tools in groups.items():
        for tool, text in tools.items():
            if tool in descriptions:
                raise ValueError(f"命令重复登记 {tool}")
            if any(not isinstance(x, str) or not x.strip() or not x.isprintable() or
                   any(c in x for c in '|<>[]"\\`') for x in (group, text)):
                raise ValueError(f"命令说明须为单行纯文本 {tool}")
            descriptions[tool] = text
    if set(descriptions) != TOOLS or set(ci.DOTNET) | ci.CPP | ci.GO != TOOLS:
        raise ValueError("命令目录、版本索引与项目源码不符")
    return dict(conf, publisher=owner, suite_version=version,
                site_url=f"https://{owner}.github.io/{name}", descriptions=descriptions)


def save(path, value):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("xb") as stream:
        stream.write(value.encode() if isinstance(value, str) else value)


def recipe(data):
    allowed = {"0002-Config-for-MSVC.patch", "0003-Add-export.patch", "0004-ModuleFileName.patch",
               "portfile.cmake", "usage", "vcpkg-cmake-wrapper.cmake", "vcpkg.json"}
    clean = io.BytesIO()
    with zipfile.ZipFile(io.BytesIO(data)) as archive, zipfile.ZipFile(clean, "w") as rebuilt:
        if len(archive.namelist()) != len(allowed) or set(archive.namelist()) != allowed:
            raise ValueError("libiconv 端口文件有变化，须复核")
        hashes = {}
        for entry in archive.infolist():
            if entry.file_size > 256 * 1024 or entry.comment or entry.extra:
                raise ValueError("端口材料异常")
            content = archive.read(entry).decode("utf-8")
            rebuilt.writestr(zipfile.ZipInfo(entry.filename), content.encode(), zipfile.ZIP_DEFLATED)
            hashes[entry.filename] = p.sha(content.replace("\r\n", "\n").encode())
            if entry.filename == "portfile.cmake" and ci.LIBICONV_SHA512 not in content:
                raise ValueError("端口来源不符")
            if verify.portable.evidence.SECRET_PATTERN.search(content):
                raise ValueError("端口材料疑似含凭据")
        # 固定基线 libiconv 1.18#3 经 ci.cpp_release_options 映射路径、去除静态库版本资源。
        # 只归一化 Git 检出行尾。原始端口不能替代实际参与构建的配方。
        if p.sha(json.dumps(hashes, sort_keys=True).encode()) != "ff3f70489aa324350502f7ba160b602a7ea5d03a072945208214118489773b73":
            raise ValueError("端口内容与审核的补丁和配方不一致")
    return clean.getvalue()


def portable_guide(rid):
    # 已验明内部 ZIP 的构建说明，用户下载的整套工具改用对应平台的使用说明。
    if rid not in p.PLATFORMS:
        raise ValueError("便携包平台无效")
    return (ROOT / f"docs/distribution/portable-{rid}.md").read_text("utf-8")


def unpack(directory, dest, pinned):
    """在同一内存快照上核对、读取，不执行上传的程序或重链脚本。"""
    directory = p.no_links(directory)
    names = {rid: f"xutils-portable-{rid}.zip" for rid in sorted(p.PLATFORMS)}
    versions = {t: ci.source_version(t) for t in TOOLS}
    if {f.name for f in directory.iterdir()} != {*names.values(), "SHA256SUMS"}:
        raise ValueError("内部输入须恰为两个平台的便携 ZIP 与校验清单")
    sums = p.no_links(directory / "SHA256SUMS").read_bytes()
    if p.sha(sums) != pinned:
        raise ValueError("内部校验清单摘要不匹配")
    indices = set()
    for rid, name in names.items():
        with p.no_links(directory / name).open("rb") as stream:
            data = stream.read(4 * p.LIMIT + 1)
        line = f"{p.sha(data)}  {name}\n".encode()
        if len(data) > 4 * p.LIMIT or not sums.startswith(line):
            raise ValueError("内部候选摘要不匹配")
        sums = sums[len(line):]
        with zipfile.ZipFile(io.BytesIO(data)) as archive:
            doc = verify.check_archive(archive, rid, versions, None)
            indices.add(doc["indexSha256"])
            for key in archive.namelist():
                if key in ("README.zh-CN.md", RELINK + "project-source.tar.gz", RELINK + "README.zh-CN.md"):
                    continue
                body = archive.read(key)
                if key.endswith((".json", ".txt")):
                    verify.portable.public_text(key, body)
                elif key == RELINK + "port-recipe.zip":
                    body = recipe(body)
                elif key == RELINK + "libiconv-source.tar.gz":
                    if hashlib.sha512(body).hexdigest() != ci.LIBICONV_SHA512:
                        raise ValueError("libiconv 源码不匹配")
                elif key == RELINK + "relink.py":
                    if body.splitlines() != (ROOT / "scripts/encx-relink.py").read_bytes().splitlines():
                        raise ValueError("重链程序来源不符")
                save(dest / rid / key, body)
        if rid == "win-x64":
            directory_dep = dest / rid / "materials/watchfile"
            deps = p.loads((directory_dep / "dependencies.json").read_bytes())
            if "bundledRuntime" not in deps:
                # 早期内部 CI 只在顶层清单记录此 DLL。对外补齐精确的许可版本和文件摘要。
                licenses = p.loads((directory_dep / "third-party.json").read_bytes())
                version = next(r["version"] for r in licenses if r["component"] == "openssl")
                dll = "libcrypto-3-x64.dll"
                deps["bundledRuntime"] = [dict(file=dll, version=version, component="openssl",
                                               sha256=p.sha((dest / rid / "bin" / dll).read_bytes()))]
                (directory_dep / "dependencies.json").write_bytes(p.encoded(deps))
        save(dest / rid / "README.zh-CN.md", portable_guide(rid))
    if sums or len(indices) != 1:
        raise ValueError("双端来源不一致或多余校验项")
    save(dest / "win-x64" / RELINK / "README.zh-CN.md", """# Encx 与 GNU libiconv 1.18

允许修改 LGPL 2.1 库、重新链接应用，为调试库修改而逆向工程应用。
libiconv-source.tar.gz 是原始上游源码。port-recipe.zip 含实际构建所用的 vcpkg 配方及补丁。
重建静态库时请使用包内配方，保留编译路径映射并跳过 DLL 版本资源。
使用随附的应用对象和库，在 VS x64 Native Tools 中用 Python 运行本目录的 relink.py。
参数 --link、--iconv、--charset 和 --output 分别取 link.exe、替换用 iconv.lib、
同配置的 charset.lib 及新程序的绝对路径。原始静态包的 charset-debug.lib 保留历史文件名。
动态构建请同时提供兼容的 iconv-2.dll。完整许可在上一级 licenses 目录。
""")


@contextmanager
def signing(production):
    if production:
        linux.signing_key()
        yield
        return
    before = os.environ.copy()
    with tempfile.TemporaryDirectory(prefix="xutils-key-") as folder:
        try:
            os.environ["GNUPGHOME"] = folder
            linux.run("gpg", "--batch", "--pinentry-mode", "loopback", "--passphrase", "",
                      "--quick-gen-key", "xutils private test only", "ed25519", "sign", "1d")
            records = linux.run("gpg", "--batch", "--with-colons", "--list-secret-keys").decode()
            os.environ["XUTILS_APT_FINGERPRINT"] = next(
                r.split(":")[9] for r in records.splitlines() if r.startswith("fpr:"))
            yield
        finally:
            subprocess.run(["gpgconf", "--homedir", folder, "--kill", "gpg-agent"], timeout=10, check=False)
            os.environ.clear()
            os.environ.update(before)


def files(root):
    for f in sorted(root.rglob("*")):
        if f.is_symlink():
            raise ValueError("交付目录内存在链接")
        if f.is_file():
            yield f.relative_to(root).as_posix(), f


def digests(root):
    return {name: p.sha(f.read_bytes()) for name, f in files(root)}


def checksums(root):
    return "".join(f"{value}  {name}\n" for name, value in digests(root).items())


def suite(root, out, version):
    out.mkdir()
    windows._zip(out / f"xutils-{version}-windows-x64.zip",
                 {name: f.read_bytes() for name, f in files(root / "win-x64")})
    with ((out / f"xutils-{version}-linux-x64.tar.gz").open("xb") as stream,
          gzip.GzipFile(filename="", fileobj=stream, mode="wb", mtime=0, compresslevel=6) as compressed):
        with tarfile.open(fileobj=compressed, mode="w") as archive:
            for name, path in files(root / "linux-x64"):
                info = tarfile.TarInfo(name)
                info.mode = 0o755 if name.startswith("bin/") else 0o644
                info.size = path.stat().st_size
                with path.open("rb") as source:
                    archive.addfile(info, source)


def single_files(versions, suite_version):
    """同一版单品在历史登记中的逻辑路径与本次分发位置。"""
    paths = {}
    for name, version in sorted(versions.items()):
        win, tar, deb = reuse._names(name, version)
        for logical in (win, tar):
            paths[logical] = f"assets/{name}-{version}-{Path(logical).name}"
        paths[deb] = "site/" + deb
    meta = f"apt/pool/main/x/xutils-all_{suite_version}-1_all.deb"
    paths[meta] = "site/" + meta
    return paths


def snapshot(site, output):
    """在审核时固定签名后的 APT 源和静态首页，部署无需再签名或重建。"""
    total = 0
    with tarfile.open(output, "x", format=tarfile.USTAR_FORMAT) as archive:
        for name, path in files(site):
            if name != "index.html" and not name.startswith("apt/"):
                raise ValueError(f"站点不应包含 {name}")
            info = tarfile.TarInfo(p.safe_name(name))
            info.size = path.stat().st_size
            total += info.size
            if total > SITE_LIMIT:
                raise ValueError("Pages 内容超过本项目容量预算")
            with path.open("rb") as source:
                archive.addfile(info, source)
    return total


def attachments(target, version, fingerprint):
    site, assets = target / "site", target / "assets"
    versions = {t: ci.source_version(t) for t in TOOLS}
    locations = single_files(versions, version)
    # 生成渠道清单、完成同版复用后，再将单品从私有暂存目录移到正式附件。
    for name, dest in locations.items():
        if dest.startswith("assets/"):
            (site / name).rename(target / dest)
    meta = site / "downloads/xutils-all" / version / "windows-x64.zip"
    meta.rename(assets / f"xutils-all-{version}-windows-x64.zip")
    for folder in sorted((site / "downloads").rglob("*"), reverse=True):
        folder.rmdir()
    (site / "downloads").rmdir()
    records = {name: p.sha((target / path).read_bytes()) for name, path in locations.items()}
    save(target / "repo/registry.json", p.encoded(dict(version=version, fingerprint=fingerprint, files=records)))
    size = snapshot(site, assets / f"xutils-{version}-apt-amd64.tar")
    save(assets / "SHA256SUMS", checksums(assets))
    return size


def install_guide(config, repo, fingerprint):
    guide = (ROOT / "docs/user/install.md").read_text("utf-8")
    guide = re.sub(r"<!-- private:start -->\n.*?<!-- private:end -->\n", "", guide, flags=re.S)
    if fingerprint is not None and not re.fullmatch("[A-F0-9]{40}", fingerprint):
        raise ValueError("安装指南需要完整的公钥指纹")
    if fingerprint is None:
        guide = guide.replace("# 安装 xutils\n", "# 安装 xutils\n\n> 本地预览。软件源和下载地址尚未开放。\n")
        apt = "正式签名后，此处将提供添加 APT 软件源的命令和公钥指纹。"
    else:
        source = (ROOT / "docs/distribution/apt.md.in").read_text("utf-8")
        apt = (source.replace("@SITE@", config["site_url"]).replace("@SOURCES@", linux.apt_source(config).rstrip())
               .replace("@FINGERPRINT@", fingerprint))
    parts = {
        "scoop": f"```powershell\nscoop bucket add xutils {repo}.git\n```\n",
        "apt": apt.rstrip(),
        "downloads": f"[下载整套工具]({repo}/releases/latest) · [按命令下载]({config['site_url']}/)\n",
    }
    for marker, value in parts.items():
        key = "<!-- " + marker + " -->"
        if guide.count(key) != 1:
            raise ValueError("安装指南缺少唯一的插入位置 " + marker)
        guide = guide.replace(key, value)
    if "<!--" in guide or re.search(r"@[A-Z]+@", guide):
        raise ValueError("安装指南残留未处理的标记")
    return re.sub(r"\n{3,}", "\n\n", guide).rstrip() + "\n"


def schema_strings(value):
    if isinstance(value, dict):
        if "$ref" in value and not value["$ref"].startswith("#"):
            raise ValueError("公开 Schema 不允许依赖外部文件")
        for key, item in value.items():
            yield key
            yield from schema_strings(item)
    elif isinstance(value, list):
        for item in value:
            yield from schema_strings(item)
    elif isinstance(value, str):
        yield value


def public_manuals(repo):
    for name in sorted(TOOLS):
        path = ROOT / f"docs/user/tools/{name}.md"
        text = path.read_text(encoding="utf-8").rstrip()
        text = text.replace(f"[完整参数、结果与退出码](../../tools/{name}.md)", f"参数见 `{name} --help`")
        if name == "jsoncheck":
            text = text.replace("[错误码](../../tools/jsoncheck.md)", "`jsoncheck --help` 中的退出码")
        text = text.replace("[按任务找工具](../tasks.md)", "[全部命令](../README.md#命令一览)")
        text = text.replace("../install.md", "../INSTALL.md").replace("../../schemas/", "../schemas/")
        allowed = {f"{t}.md" for t in TOOLS} | {"../README.md#命令一览", "../INSTALL.md"}
        allowed.update(f"../schemas/{filename}" for filename in SCHEMA_FILES)
        if set(re.findall(r"\]\(([^)]+)\)", text)) - allowed:
            raise ValueError(f"手册含未公开的链接 {name}")
        verify.portable.public_text(path.name, text.encode())
        save(repo / "tools" / path.name, text + "\n")
    for filename in sorted(SCHEMA_FILES):
        path = ROOT / "docs/schemas" / filename
        data = path.read_bytes()
        doc = p.loads(data)
        if verify.portable.evidence.secret_values(doc):
            raise ValueError("公开 Schema 含敏感字段")
        # 在解码后检查所有键和值。正则的 JSON 转义反斜杠并非网络路径。
        verify.portable.public_text("schema.txt", "\n".join(schema_strings(doc)).encode())
        save(repo / "schemas" / path.name, data)


def release_notes(config, update):
    version = config["suite_version"]
    folder = ROOT / "docs/distribution"
    path = folder / (f"updates/{version}.md" if update else "changes.md")
    if not path.is_file() or not (changes := path.read_text("utf-8").strip()):
        raise ValueError(f"请补充本次面向用户的更新说明 {path.name}")
    if update and "首个公开版本" in changes:
        raise ValueError("更新说明不能沿用首发文案")
    return changes + "\n"


def manuals(output, config, fingerprint, *, update=False):
    version, site = config["suite_version"], config["site_url"]
    repo = "https://github.com/" + config["repo"]
    public_manuals(output / "repo")
    rows, directory = [], []
    manual_url = f"{repo}/blob/xutils-v{version}/"
    for title, group in config["tools"].items():
        entries = []
        for name, description in group.items():
            v = ci.source_version(name)
            win = windows.asset_url(config, name, v, "windows-x64.zip")
            tar = windows.asset_url(config, name, v, "linux-x64.tar.gz")
            entries.append(f'[`{name}`](tools/{name}.md "{description}")')
            rows.append(f'<tr><th scope="row"><a href="{manual_url}tools/{name}.md">{name}</a>'
                        f'<small>{v}</small></th><td>{html.escape(description)}</td>'
                        f'<td><a href="{win}" aria-label="{name} Windows ZIP">Windows</a>'
                        f'<a href="{tar}" aria-label="{name} Linux tar.gz">Linux</a></td></tr>')
        directory.append(f"| {title} | {' '.join(entries)} |")
    templates = ROOT / "docs/distribution"
    readme = (templates / "README.md.in").read_text("utf-8").replace("@COMMANDS@", "\n".join(directory))
    index = (templates / "index.html.in").read_text("utf-8").replace("@ROWS@", "\n".join(rows))
    for marker, suffix in [("@WIN_SIZE@", "windows-x64.zip"), ("@LINUX_SIZE@", "linux-x64.tar.gz")]:
        archive = output / "assets" / f"xutils-{version}-{suffix}"
        index = index.replace(marker, f" · {archive.stat().st_size / 1_000_000:.1f} MB" if archive.is_file() else "")
    docs = {"repo/README.md": readme, "repo/INSTALL.md": install_guide(config, repo, fingerprint),
            "site/index.html": index, "RELEASE.md": release_notes(config, update)}
    for name, text in docs.items():
        text = text.replace("@REPO@", repo).replace("@SITE@", site).replace("@VERSION@", version)
        if re.search(r"@[A-Z_]+@", text):
            raise ValueError(f"文档仍含模板标记 {name}")
        verify.portable.public_text(name, text.encode())
        save(output / name, text)
    save(output / "repo/LICENSE", (ROOT / "LICENSE").read_bytes())
    if fingerprint is None:
        # 单独保留能在文件管理器里直接打开的离线入口。绝不进入公开仓库、站点或附件。
        local = (output / "site/index.html").read_text("utf-8")
        local = (local.replace(f"{repo}/releases/download/xutils-v{version}/", "assets/")
                 .replace(manual_url, "repo/")
                 .replace(f"{repo}/releases/tag/xutils-v{version}", "RELEASE.md")
                 .replace("</header>", "</header><p>本机预览，文件尚未发行。</p>"))
        save(output / "预览.html", local)


def production_input(root):
    # 公开签名只接受同一版源码的完整候选。跨提交复用须在此后通过已发布登记进行。
    head = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True, timeout=10).strip()
    if not re.fullmatch("[a-f0-9]{40}", head):
        raise ValueError("源码提交身份无效")
    for rid in p.PLATFORMS:
        rows = p.loads((root / rid / "versions.json").read_bytes())["tools"]
        if any(r["sourceCommit"] != head for r in rows):
            raise ValueError("正式签名只接受当前提交的完整原生候选")


def check_retained(path):
    # 供旧 APT 索引取回的上一版 deb 不在当前双平台目录中，也要在签名前检查。
    raw = linux.run("dpkg-deb", "--fsys-tarfile", path)
    with tarfile.open(fileobj=io.BytesIO(raw), mode="r:") as archive:
        for item in archive:
            name = item.name.removeprefix("./")
            if not item.isdir() and name.startswith("usr/bin/"):
                if not item.isfile() or item.issparse() or not 0 < item.size <= p.LIMIT:
                    raise ValueError("保留软件包中的程序异常")
                privacy.check_binary(archive.extractfile(item).read(), name)


def assemble(args):
    config = configuration(args.date)
    if args.registry_sha256 and not re.fullmatch("[a-f0-9]{64}", args.registry_sha256):
        raise ValueError("历史登记摘要必须是 SHA256")
    if bool(args.run) != args.production:
        raise ValueError("正式签名必须指定手动候选运行编号，预览无需该参数")
    origin = None
    if args.production:
        import candidate
        origin = candidate.verify(args.portable, args.run, args.sha256)
        # 获取候选的只读凭据不传给签名、打包或校验子进程。
        os.environ.pop("XUTILS_ACTIONS_TOKEN", None)
    output = args.out.absolute()
    if output.exists() or output.is_symlink():
        raise ValueError("目标必须是新目录")
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as work, tempfile.TemporaryDirectory(dir=output.parent) as stage:
        root, target = Path(work), Path(stage) / "new"
        target.mkdir()
        unpack(args.portable, root, args.sha256)
        privacy.inspect_payloads(root)
        if args.production:
            production_input(root)
        registry_hash = args.registry_sha256
        callback = None
        retained = {}
        if registry_hash:
            import publish
            raw = publish.download("https://raw.githubusercontent.com/" + config["repo"] +
                                   "/main/registry.json", registry_hash)
            registry = p.loads(raw)
            if args.production and registry["fingerprint"] != os.environ.get("XUTILS_APT_FINGERPRINT", "").upper():
                raise ValueError("APT 公钥变更须单独安排轮换")
            retained = reuse.prepare(root, target, config, registry, publish.download)
            # 同版复用会替换程序和重链材料，不能沿用替换前的检查结果。
            privacy.inspect_payloads(root)
            for name in retained:
                check_retained(root / "retained" / name)
            callback = lambda: reuse.apply(root, target, config)
        suite(root, target / "assets", args.date)
        windows.generate(root / "win-x64", target, config)
        with signing(args.production):
            linux.generate(root / "linux-x64", target, config, before_sign=callback)
            fingerprint = os.environ["XUTILS_APT_FINGERPRINT"].upper()
        manuals(target, config, fingerprint if args.production else None, update=bool(registry_hash))
        # 新索引只列当前 31 包。上一版有变化的文件留给还持有旧索引的用户。
        for name, digest in retained.items():
            data = (root / "retained" / name).read_bytes()
            if p.sha(data) != digest:
                raise ValueError("保留的上一版软件包已变化")
            save(target / "site" / name, data)
        sizes = attachments(target, args.date, fingerprint)
        review = dict(version=args.date, origin=origin, repository=config["repo"], production=args.production,
                      input_sha256=args.sha256, registry_sha256=registry_hash, fingerprint=fingerprint, site_bytes=sizes,
                      local_paths=[], retained=retained,
                      files=digests(target))
        save(target / "review.json", p.encoded(review))
        target.rename(output)
    print(json.dumps(dict(directory=str(output), production=args.production, site_bytes=sizes,
                          review_sha256=p.sha((output / "review.json").read_bytes())), ensure_ascii=False))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["preview"])
    parser.add_argument("--portable", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--date", required=True, help="套件日期，例如 2026.12.13")
    parser.add_argument("--sha256", required=True, help="独立核对过的内部 SHA256SUMS 文件摘要")
    parser.add_argument("--registry-sha256", default="", help="后续发行从分发仓库校验并复用历史单品")
    parser.add_argument("--run", help="正式签名前只读核实的私仓手动候选编号")
    parser.add_argument("--production", action="store_true", help="仅受控本地环境可用正式密钥签名，不发布")
    args = parser.parse_args()
    if os.name == "nt":
        if args.production or args.run:
            raise ValueError("正式签名须在受控的 Linux 环境内运行")
        def wsl(path):
            return subprocess.check_output(["wsl.exe", "--exec", "wslpath", "-a", "-u",
                                            str(path.absolute())], text=True, timeout=20).strip()
        subprocess.run(["wsl.exe", "--exec", "/usr/bin/python3", "-B", wsl(Path(__file__)), "preview",
                        "--portable", wsl(args.portable), "--out", wsl(args.out), "--date", args.date,
                        "--sha256", args.sha256, "--registry-sha256", args.registry_sha256], check=True, timeout=900)
    else:
        assemble(args)


if __name__ == "__main__":
    main()
