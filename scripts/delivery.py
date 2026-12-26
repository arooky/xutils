"""把核对过的两份内部候选转为发行附件和软件源。在 Linux 或 WSL 内生成。"""
import argparse
from contextlib import contextmanager
from datetime import date
import gzip
import hashlib
import html
from html.parser import HTMLParser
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
from urllib.error import HTTPError, URLError
import zipfile

import ci
from channels import linux, privacy, reuse, windows

p = ci.p
verify = ci.module("verify-download")
ROOT = ci.ROOT
RELINK = "materials/encx/relink/"
TOOLS = ci.versions.TOOLS
SITE_LIMIT = 950_000_000


def project():
    conf = tomllib.loads((ROOT / "distribution.toml").read_text(encoding="utf-8"))
    owner, name = conf["repo"].split("/")
    if (not re.fullmatch(r"[a-zA-Z0-9-]+/[a-zA-Z0-9-]+", conf["repo"])
            or conf["license"] != "MIT"):
        raise ValueError("无效发行身份")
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
    return dict(conf, publisher=owner, site_url=f"https://{owner}.github.io/{name}", descriptions=descriptions)


def configuration(version):
    if not re.fullmatch(p.SEMVER, version) or len(version.split(".")[0]) != 4:
        raise ValueError("无效发行日期，请用不补零的 年.月.日")
    date(*(int(i) for i in version.split(".")))
    return dict(project(), suite_version=version)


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
            if verify.portable.SECRET_PATTERN.search(content):
                raise ValueError("端口材料疑似含凭据")
        # 固定基线 libiconv 1.18#3 经 ci.cpp_release_options 映射路径、去除静态库版本资源。
        # 只归一化 Git 检出行尾。原始端口不能替代实际参与构建的配方。
        if p.sha(json.dumps(hashes, sort_keys=True).encode()) != "c0b4569cfe30e64b803b4233a21cecd765b702c638fe5f4054d98f2681c6f2df":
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
    """软件源只存放 Scoop 和 APT 所需的文件。"""
    names = {path for name, v in versions.items() for path in reuse._names(name, v)}
    names.add(f"apt/pool/main/x/xutils-all_{suite_version}-1_all.deb")
    names.add(f"downloads/xutils-all/{suite_version}/windows-x64.zip")
    return {name: "site/" + name for name in sorted(names)}


def snapshot(site, output):
    """在审核时固定签名后的 APT 源和静态首页，部署无需再签名或重建。"""
    total = 0
    with tarfile.open(output, "x", format=tarfile.USTAR_FORMAT) as archive:
        for name, path in files(site):
            if name not in ("index.html", "registry.json") and not name.startswith(("apt/", "downloads/")):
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
    if {f.name for f in assets.iterdir()} != {f"xutils-{version}-{suffix}" for suffix in
                                             ("windows-x64.zip", "linux-x64.tar.gz")}:
        raise ValueError("发行附件只能包含两份整套便携包和校验清单")
    records = {name: p.sha((target / path).read_bytes()) for name, path in locations.items()}
    save(site / "registry.json", p.encoded(dict(version=version, fingerprint=fingerprint, files=records)))
    size = snapshot(site, target / "site.tar")
    save(assets / "SHA256SUMS", checksums(assets))
    return size


def apt_instructions(config, fingerprint):
    # 仓库页面不依赖某次签名。下载页只能使用本次正式签名的指纹。
    source = (ROOT / "docs/distribution/apt.md.in").read_text("utf-8")
    if fingerprint is None:
        hint = "在 Bash 提示时粘贴核实过的 40 位十六进制指纹，不含空格。"
        expected = 'read -r -p "xutils APT 主密钥指纹： " expected < /dev/tty\n  expected=${expected^^}'
    else:
        if not re.fullmatch("[A-F0-9]{40}", fingerprint):
            raise ValueError("安装指南需要完整的公钥指纹")
        hint = f"`{fingerprint}`"
        expected = f"expected='{fingerprint}'"
    return (source.replace("@SITE@", config["site_url"]).replace("@SOURCES@", linux.apt_source(config).rstrip())
            .replace("@KEY_HINT@", hint).replace("@EXPECTED@", expected))


def apt_guide(config, fingerprint):
    if fingerprint is None:
        return "本地预览不提供添加软件源的命令。请勿信任临时测试密钥。"
    return apt_instructions(config, fingerprint)


APT_START = "<!-- xutils:apt (scripts/dev.py sync-apt) -->"
APT_END = "<!-- /xutils:apt -->"
APT_PAGES = ("README.md", "docs/user/install.md")


def inline_apt(page, body):
    if page.count(APT_START) != 1 or page.count(APT_END) != 1 or page.index(APT_START) > page.index(APT_END):
        raise ValueError("APT 配置区间缺失、重复或顺序有误")
    before, rest = page.split(APT_START)
    return before + APT_START + "\n\n" + body.strip() + "\n\n" + APT_END + rest.split(APT_END)[1]


def sync_apt_docs(*, write=False):
    """GitHub 直接显示两个 Markdown 文件。只同步标记内的安装步骤。"""
    body = apt_instructions(project(), None)
    changes = {}
    for path in APT_PAGES:
        file = ROOT / path
        page = file.read_text("utf-8")
        updated = inline_apt(page, body)
        if updated != page:
            changes[file] = updated
    if changes and not write:
        raise ValueError("APT 说明与模板不符，请运行 python -B scripts/dev.py sync-apt")
    for file, updated in changes.items():
        file.write_text(updated, encoding="utf-8")


def schema_strings(value, *, properties=False):
    if isinstance(value, dict):
        if "$ref" in value and not value["$ref"].startswith("#"):
            raise ValueError("公开 Schema 不允许依赖外部文件")
        for key, item in value.items():
            # 属性名可用于描述敏感字段的类型，不能附带示例或默认值。
            if (key.lower() in verify.portable.SECRET_KEYS
                    and not (properties and item == {"type": "string"})):
                raise ValueError("公开 Schema 含敏感字段")
            yield key
            if key == "pattern" and isinstance(item, str):
                # 时间格式里的 \d\d:\d\d 是正则数字占位，不能把 d:\ 误判为盘符。
                item = re.sub(r"\\d(?=:\\d)", "[0-9]", item)
            yield from schema_strings(item, properties=key == "properties")
    elif isinstance(value, list):
        for item in value:
            yield from schema_strings(item)
    elif isinstance(value, str):
        yield value


def check_public_sources():
    """直接核对公开的源文件，不再复制出第二套手册。"""
    for path in (ROOT / "docs/user").rglob("*.md"):
        verify.portable.public_text(path.name, path.read_bytes())
    for path in (ROOT / "docs/schemas").glob("*.json"):
        doc = p.loads(path.read_bytes())
        verify.portable.public_text("schema.txt", "\n".join(schema_strings(doc)).encode())


def markdown_prose(page):
    """检查页面导航时跳过注释和代码围栏内的示例。"""
    page = re.sub(r'<!--.*?(?:-->|\Z)', '', page, flags=re.S)
    prose, fence = [], None
    for line in page.splitlines():
        if fence:
            if re.fullmatch(r' {0,3}' + re.escape(fence[0]) + r'{' + str(len(fence)) + r',}\s*', line):
                fence = None
            continue
        opening = re.match(r' {0,3}(`{3,}|~{3,})(.*)$', line)
        if opening and (opening[1][0] != '`' or '`' not in opening[2]):
            fence = opening[1]
        else:
            prose.append(line)
    return '\n'.join(prose)


def heading_ids(page):
    # 手册内使用 Markdown 井号标题。
    return {re.sub(r"[^\w -]", "", title).lower().replace(" ", "-")
            for title in re.findall(r"^ {0,3}#{1,6}[ \t]+(.+?)\s*$", markdown_prose(page), re.M)}


class PageLinks(HTMLParser):
    """在渲染结果中检查相邻链接，保留句内引用、代码示例和分列的表格。"""
    blocks = {"p", "div", "li", "td", "th", "tr", "pre", "section", "article", "br", "hr",
              "h1", "h2", "h3", "h4", "h5", "h6", "summary", "details", "nav", "footer"}

    def __init__(self, name):
        super().__init__()
        self.name = name
        self.in_link = False
        self.line = []

    def finish_line(self):
        text = "".join(self.line)
        self.line.clear()
        if (re.search(r"\0[\s·•‧⋅|｜丨/／\\>»→—–:：+\-]*\0", text)
                or text.count("\0") > 1 and re.fullmatch(r"[\0\s、，,；;。]+", text)):
            raise ValueError(f"{self.name} 出现成排导航链接，请在对应操作处写明用途")

    def handle_starttag(self, tag, attrs):
        if tag in self.blocks:
            self.finish_line()
        elif tag == "a" and "href" in dict(attrs):
            self.line.append("\0")
            self.in_link = True

    def handle_endtag(self, tag):
        if tag == "a":
            self.in_link = False
        elif tag in self.blocks:
            self.finish_line()

    def handle_data(self, data):
        if not self.in_link:
            self.line.append(data)


def check_navigation(pages):
    for name, body in pages.items():
        parser = PageLinks(name)
        parser.feed(body)
        parser.close()
        parser.finish_line()


def page_text(text, config):
    return (text.replace("@REPO@", "https://github.com/" + config["repo"])
            .replace("@SITE@", config["site_url"]).replace("@VERSION@", config["suite_version"]))


def release_notes(config, update):
    version = config["suite_version"]
    folder = ROOT / "docs/distribution"
    path = folder / (f"updates/{version}.md" if update else "changes.md")
    if not path.is_file() or not (changes := path.read_text("utf-8").strip()):
        raise ValueError(f"请补充本次面向用户的更新说明 {path.name}")
    changes = page_text(changes, config)
    first = folder / "changes.md"
    if update and first.is_file() and changes.split() == page_text(first.read_text("utf-8"), config).split():
        raise ValueError("更新说明不能沿用首发文案")
    return changes + "\n"


def render_markdown(pages):
    # 使用 PowerShell 7 自带的 Markdig。在标准输入传递文档，不将正文作为脚本执行。
    script = """
$ErrorActionPreference = 'Stop'
$null = ConvertFrom-Markdown -InputObject 'x'
$b = [Markdig.MarkdownPipelineBuilder]::new()
$null = [Markdig.MarkdownExtensions]::UseAutoIdentifiers($b,[Markdig.Extensions.AutoIdentifiers.AutoIdentifierOptions]::GitHub)
$null = [Markdig.MarkdownExtensions]::UsePipeTables($b, $null)
$parser = $b.Build()
$pages = [Console]::In.ReadToEnd() | ConvertFrom-Json -AsHashtable
foreach ($key in @($pages.Keys)) { $pages[$key] = [Markdig.Markdown]::ToHtml($pages[$key], $parser, $null) }
[Console]::Write(($pages | ConvertTo-Json -Compress))
"""
    return json.loads(subprocess.check_output(
        ["pwsh", "-NoProfile", "-NonInteractive", "-Command", script],
        input=json.dumps(pages).encode(), timeout=40))


def html_page(title, body):
    return f"""<!doctype html><html lang="zh-CN"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<meta http-equiv="Content-Security-Policy" content="default-src 'none';style-src 'unsafe-inline'">
<title>{title}</title><style>
body{{font:16px/1.7 system-ui,sans-serif;max-width:940px;padding:1rem 5%;margin:auto;color:#202935}}
a{{color:#065fbc}} h1,h2{{line-height:1.4;margin:1.4em 0 .5em}} h2,section{{border-top:1px solid #d5dce3;padding-top:1em}}
nav{{display:flex;gap:1.2rem;flex-wrap:wrap;margin-bottom:1rem}} section{{margin-top:2rem}}
code,pre{{background:#f4f6f8;border-radius:.35rem;padding:.12em .3em;overflow-wrap:anywhere}}
pre{{padding:1rem;overflow:auto}}table{{display:block;max-width:100%;overflow:auto;border-collapse:collapse}}
th,td{{text-align:left;border:1px solid #d5dce3;padding:.4rem .8rem}}tr:nth-child(even){{background:#f8fafc}}
</style><main>{body}</main></html>"""


def apt_page(body):
    return html_page("添加 xutils 软件源", "<h1>添加 xutils APT 软件源</h1>" + body)


def manuals(output, config, fingerprint, *, update=False):
    version = config["suite_version"]
    notes = release_notes(config, update)
    check_public_sources()
    pages = {"home": (ROOT / "README.md").read_text("utf-8"),
             "install": (ROOT / "docs/user/install.md").read_text("utf-8"),
             "notes": notes, "apt": apt_guide(config, fingerprint)}
    index = page_text((ROOT / "docs/distribution/index.html.in").read_text("utf-8"), config)
    for marker, suffix in [("@WIN_SIZE@", "windows-x64.zip"), ("@LINUX_SIZE@", "linux-x64.tar.gz")]:
        archive = output / "assets" / f"xutils-{version}-{suffix}"
        index = index.replace(marker, f" ({archive.stat().st_size / 1_000_000:.1f} MB)" if archive.is_file() else "")
    for key in ("home", "install"):
        if APT_START in pages[key] or APT_END in pages[key]:
            pages[key] = inline_apt(pages[key], pages["apt"])
    rendered = render_markdown(pages)
    if index.count("@APT_GUIDE@") != 1:
        raise ValueError("下载页需要一份 APT 配置")
    index = index.replace("@APT_GUIDE@", rendered["apt"])
    check_navigation({**rendered, "index.html": index})
    for name, text in {**pages, "index": index}.items():
        if re.search(r"@[A-Z_]+@", text):
            raise ValueError(f"文档仍含模板标记 {name}")
        verify.portable.public_text(name + ".md", text.encode())
    save(output / "RELEASE.md", notes)
    save(output / "site/index.html", index)
    save(output / "site/apt/index.html", apt_page(rendered["apt"]))
    # 阅读副本只进入审核目录，源码仓的文档不在发布过程中重写。
    base = f'https://github.com/{config["repo"]}/blob/xutils-v{version}/'
    def local_links(page, prefix):
        def resolve(m):
            url = m[1]
            if url.startswith(("https:", "http:", "#")):
                return m[0]
            if url.startswith("docs/user/install.md"):
                return 'href="#' + (url.partition("#")[2] or "install") + '"'
            return f'href="{base}{prefix}{url}"'
        return re.sub('href="([^"]+)"', resolve, page)

    archives = sorted(x.name for x in (output / "assets").glob("*"))
    # 校验清单在站点快照完成后才写入。单独预览文案时不创建空链接。
    files = "".join(f'<li><a href="assets/{html.escape(name)}">{html.escape(name)}</a></li>'
                    for name in archives + (["SHA256SUMS"] if archives else []))
    review = f"""<section id="home">{local_links(rendered["home"], "")}</section>
<section id="install">{local_links(rendered["install"], "docs/user/")}</section>
<section id="release"><h1>xutils {version}</h1>{rendered["notes"]}<h2>上传附件</h2><ul>{files}</ul><p>在<a href="site/index.html">下载页</a>核对平台和附件。</p></section>"""
    save(output / "预览.html", html_page("xutils 发行审核", review))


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
    # 旧清单仍可能引用上一版原件，重新核对待保留的程序和重链材料。
    if path.suffix == ".zip":
        with zipfile.ZipFile(path) as archive:
            if sum(item.file_size for item in archive.infolist()) > p.LIMIT:
                raise ValueError("保留包过大")
            for item in archive.infolist():
                name = p.safe_name(item.filename)
                if name.startswith("bin/") or name.startswith(RELINK) and name.endswith((".obj", ".lib")):
                    privacy.check_binary(archive.read(item), name)
        return
    raw = linux.run("dpkg-deb", "--fsys-tarfile", path)
    with tarfile.open(fileobj=io.BytesIO(raw), mode="r:") as archive:
        for item in archive:
            name = item.name.removeprefix("./")
            if not item.isdir() and name.startswith("usr/bin/"):
                if not item.isfile() or item.issparse() or not 0 < item.size <= p.LIMIT:
                    raise ValueError("保留软件包中的程序异常")
                privacy.check_binary(archive.extractfile(item).read(), name)


def assemble(args, *, prepare=False):
    config = configuration(args.date)
    if args.registry_sha256 and not re.fullmatch("[a-f0-9]{64}", args.registry_sha256):
        raise ValueError("历史登记摘要必须是 SHA256")
    if bool(args.run) != (prepare or args.production):
        raise ValueError("只有 prepare 和正式签名需要手动候选编号")
    directory = p.no_links(args.out)
    output = directory / ("stage" if args.production else "preview") if prepare else directory
    if output.exists() or output.is_symlink():
        raise ValueError(f"目标已存在，请使用新目录或继续核对原件 {output}")
    origin = None
    portable = directory / "candidate/portable" if prepare else args.portable
    if prepare or args.production:
        import candidate
        if prepare and not portable.parent.exists():
            if args.production:
                raise ValueError("未找到要签名的候选，请先在同一目录运行 prepare 生成预览")
            portable = candidate.download(portable.parent, args.run, args.sha256)
        else:
            # 预览中断后可复用下载原件。签名前始终用外部给定的编号和摘要重新核实来源。
            verified = candidate.verify(portable, args.run, args.sha256)
            if args.production:
                origin = verified
    # 获取候选的只读凭据不传给签名、打包或校验子进程。
    os.environ.pop("XUTILS_ACTIONS_TOKEN", None)
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory() as work, tempfile.TemporaryDirectory(dir=output.parent) as stage:
        root, target = Path(work), Path(stage) / "new"
        target.mkdir()
        unpack(portable, root, args.sha256)
        privacy.inspect_payloads(root)
        if args.production:
            production_input(root)
        registry_hash = args.registry_sha256
        callback = None
        retained = {}
        if registry_hash:
            import publish
            raw = publish.download(config["site_url"] + "/registry.json", registry_hash)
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
        # 两个渠道都保留上一版被替换的文件，避免旧清单立即失效。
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
    parser.add_argument("action", choices=["preview", "prepare"],
                        help="preview 使用本机便携包，prepare 从指定运行下载或复核候选，需要联网")
    parser.add_argument("--portable", type=Path, help="preview 的双平台内部便携包目录")
    parser.add_argument("--out", type=Path, required=True,
                        help="preview 的新输出目录，或 prepare 共用的工作目录")
    parser.add_argument("--date", required=True, help="套件日期，例如 2026.12.13")
    parser.add_argument("--sha256", required=True, help="独立核对过的内部 SHA256SUMS 文件摘要")
    parser.add_argument("--registry-sha256", default="", help="更新版使用，联网校验并复用软件源中的上一版单品")
    parser.add_argument("--run", help="prepare 或正式签名使用的手动候选运行编号")
    parser.add_argument("--production", action="store_true", help="仅受控本地环境可用正式密钥签名，不发布")
    args = parser.parse_args()
    if args.action == "prepare":
        if not args.run or args.portable is not None:
            parser.error("prepare 必须指定 --run，不能混用 --portable")
    elif args.portable is None or bool(args.run) != args.production:
        parser.error("preview 需要 --portable，只有正式签名才同时指定 --production 和 --run")
    if os.name == "nt":
        if args.production or args.action == "prepare":
            parser.error("请在 Linux 或 WSL 中直接运行 prepare，正式签名须在受控 Linux 本机运行")
        def wsl(path):
            return subprocess.check_output(["wsl.exe", "--exec", "wslpath", "-a", "-u",
                                            str(path.absolute())], text=True, timeout=20).strip()
        subprocess.run(["wsl.exe", "--exec", "/usr/bin/python3", "-B", wsl(Path(__file__)), "preview",
                        "--portable", wsl(args.portable), "--out", wsl(args.out), "--date", args.date,
                        "--sha256", args.sha256, "--registry-sha256", args.registry_sha256], check=True, timeout=900)
    else:
        assemble(args, prepare=args.action == "prepare")


if __name__ == "__main__":
    try:
        main()
    except HTTPError as error:
        error.close()
        raise SystemExit(f"读取上一版软件源失败，HTTP {error.code}。请核对站点和上一版登记。") from None
    except (URLError, ConnectionError, TimeoutError):
        raise SystemExit("读取上一版软件源失败，请检查网络后用原参数重试。") from None
    except ValueError as error:
        raise SystemExit(str(error)) from None
