"""候选、预览与发行共用的开发路径检查。错误只报告包内文件名。"""
from pathlib import Path
import re


# 归一化路径分隔符和 ASCII 大小写。开发机与托管构建机使用相同的规则。
_PRIVATE = re.compile(
    rb"/(?:home|users|documents and settings|private/var/folders|root)/"
    rb"|/(?:\.ci-local|\.codex/worktrees|\.git/xutils-workflow|vcpkg_installed|buildtrees)/"
    rb"|/(?:a/_temp|(?:var/)?tmp)/xutils-(?:build|vcpkg)/"
    rb"|(?::|/mnt/[a-z])/a/xutils/xutils/"
    rb"|/(?:var/)?tmp/[^:\x00\r\n]{1,512}/(?:build[^/:\x00\r\n]{0,80}|src|cmakefiles|obj)/"
    rb"|(?::|/mnt/[a-z])/+(?:projects|repos|workspaces?|development|dev|src|source|scoopglobal|scoop)/"
    rb"|(?::/|//|/mnt/[a-z]/)[^/:\x00\r\n][^:\x00\r\n]{0,1023}\.(?:pdb|lib|obj)\b"
)

# 盘符、共享目录和常见 Unix 构建根下的项目源码。Go 符号的长度字节可以恰好
# 是斜杠，不能将 /github.com/xutils/xutils-go/ 之类的模块名当成绝对路径。
_SOURCE = re.compile(
    rb"(?:[a-z]:/|(?<![a-z0-9._:/-])/(?:/|(?:tmp|var/tmp|opt|mnt|srv|work|workspaces?|build|__w|usr/src)/))"
    rb"(?:[^/:\x00\r\n]{1,255}/){0,32}xutils-(?:cpp|dotnet|go)/"
)

# CodeView 记录允许只保留符号文件名。绝对路径不依赖开发目录名或扩展名判断。
_CODEVIEW = re.compile(rb"(?:RSDS.{20}|NB10.{12})(?:[a-zA-Z]:)?[/\\]", re.DOTALL)

# Pathx 在两端均包含演示路径转换的帮助。只认实际命令行中的固定示例，
# 不排除相同用户目录下的其他文件，或其他二进制里的相同路径。
_EXAMPLE = re.compile(
    rb'pathx commonpath --as windows "c:/users/a" "c:/users/b"'
    rb'|pathx join --as windows "c:/" users alice +# [^\x00\r\n/]{1,12}c:/users/alice(?=[\x00\r\n])'
    rb'|pathx convert "(?:c:/users/user/project|c:/eusers/euser/eproject)" (?:--|/-/-)to wsl'
    rb' +# [^\x00\r\n/]{1,12}/mnt/c/users/user/project(?=[\x00\r\n])'
)


def _personal(data: bytes, pathx: bool) -> bool:
    if _CODEVIEW.search(data):
        return True

    def matches(text):
        if pathx:
            text = _EXAMPLE.sub(b"", text)
        return (_PRIVATE.search(text) is not None
                or b"/xutils-" in text and _SOURCE.search(text) is not None)

    normalized = data.lower().replace(b"\\", b"/")
    if matches(normalized):
        return True
    # PE/ELF 和对象文件里的宽字符串未必从偶数字节起始。保留 NUL 分隔，
    # 避免把互不相关的两个字符串拼接为一条路径。
    if b"/\x00" in normalized:
        for offset in (0, 1):
            wide = normalized[offset:].decode("utf-16-le", "replace")
            if matches(wide.encode("ascii", "replace")):
                return True
    return False


def check_binary(data: bytes, name: str) -> None:
    """供原生构建在创建单品包前检查程序、DLL 和重链文件。"""
    basename = str(name).replace("\\", "/").rsplit("/", 1)[-1]
    if _personal(data, basename.lower() in ("pathx", "pathx.exe")):
        raise ValueError(f"{basename} 含开发路径，禁止打包")


def inspect_payloads(root: Path) -> None:
    """输入已由交付入口核对完整性及文件白名单。覆盖两个平台与 Encx 重链材料。"""
    hits = []
    for platform in ("win-x64", "linux-x64"):
        folders = [root / platform / "bin"]
        if platform == "win-x64" and (root / platform / "materials/encx").exists():
            folders.append(root / platform / "materials/encx/relink")
        for folder in folders:
            if folder.is_symlink():
                raise ValueError("不允许通过目录链接检查分发文件")
            for path in folder.iterdir():
                if (path.is_symlink() or not path.is_file()
                        or not re.fullmatch(r"[a-zA-Z0-9][a-zA-Z0-9._-]*", path.name)):
                    raise ValueError("分发文件名称或类型异常")
                if folder.name == "relink" and path.suffix.lower() not in (".lib", ".obj"):
                    continue
                if _personal(path.read_bytes(), path.name in ("pathx", "pathx.exe")):
                    hits.append(path.relative_to(root).as_posix())
    if hits:
        raise ValueError(f"{len(hits)} 个二进制文件含开发路径，禁止打包：" + "、".join(sorted(hits)))
