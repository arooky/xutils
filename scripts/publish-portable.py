"""将已完成双平台验收的套件放入 GitHub 草稿，推送唯一的附注标签以触发核验和发布。"""
import argparse
import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
REPO = 'arooky/xutils'
API = 'repos/' + REPO
NAMES = ('SHA256SUMS', 'xutils-portable-win-x64.zip', 'xutils-portable-linux-x64.zip')


def run(*argv):
    return subprocess.check_output(argv, cwd=ROOT, encoding='utf-8', timeout=300).strip()


def request(path):
    return json.loads(run('gh', 'api', '--hostname', 'github.com', API + '/' + path))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', required=True, type=Path)
    parser.add_argument('--portable', required=True, type=Path)
    parser.add_argument('--tag', required=True)
    parser.add_argument('--publish', action='store_true', help='确认两平台已验收，创建草稿并推送该套件标签')
    args = parser.parse_args()
    if not re.fullmatch(r'xutils-v(?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2}', args.tag):
        parser.error('须使用 xutils-v 加三段版本号')
    for path in (args.bundle, args.portable):
        if not path.is_absolute():
            parser.error('请填写绝对路径')
    pre = [sys.executable, '-B']
    run(*pre, ROOT/'scripts/check-portable.py', '--portable', args.portable, '--bundle', args.bundle)
    hashes = {n: hashlib.sha256((args.portable/n).read_bytes()).hexdigest() for n in NAMES}
    digest = hashes['SHA256SUMS']
    print(run(*pre, ROOT/'scripts/verify-download.py', '--portable', args.portable, '--sha256', digest))
    if not args.publish:
        print('预检通过，未联网，未创建标签或草稿。')
        return
    sha = run('git', 'rev-parse', 'HEAD')
    if (run('git', 'status', '--porcelain') or run('git', 'branch', '--show-current') != 'master'
            or run('git', 'remote', 'get-url', '--push', 'origin') not in
            ('https://github.com/'+REPO+'.git', 'git@github.com:'+REPO+'.git')
            or request('commits/master')['sha'] != sha):
        raise ValueError('请使用与远端一致的干净主干')
    runs = request('actions/workflows/ci.yml/runs?event=push&branch=master&head_sha='+sha)['workflow_runs']
    if not runs or runs[0]['head_sha'] != sha or runs[0]['conclusion'] != 'success':
        raise ValueError('该提交主干 CI 尚未通过')
    ref = 'refs/tags/'+args.tag
    if run('git', 'tag', '--list', args.tag) or run('git', 'ls-remote', 'origin', ref):
        raise ValueError('标签已存在，拒绝覆盖')
    notes = """## 下载与使用

每个平台选择一份 ZIP，用 SHA256SUMS 核对后完整解压。从 bin 目录运行 30 个独立命令，无需安装 Python、Go 或 .NET SDK。
- Windows x64 请保留随包 DLL。部分命令需 Microsoft VC v14 x64 运行库。
- Linux x64 需兼容的 glibc 和 libstdc++。请保留文件执行权限。
- Git 查询需要 Git。版本、使用说明和许可见 versions.json、README.zh-CN.md 和 materials。

## 本次交付

汇总已在本地双平台验收的成品，云端核对附件和 Linux 运行结果。各单品保留原版本与构建来源。单品变化见仓库 CHANGELOG.md。本次套件打包没有新增退出码或破坏性变更。"""
    print(run('gh', 'release', 'create', args.tag, '--repo', REPO, '--draft', '--target', sha,
              '--title', 'xutils '+args.tag.split('-v')[1], '--notes', notes, *(args.portable/n for n in NAMES)), flush=True)
    drafts = [x for x in request('releases?per_page=100') if x['tag_name'] == args.tag and x['draft']]
    if len(drafts) != 1 or drafts[0]['target_commitish'] != sha:
        raise ValueError('草稿身份不符，未推送标签')
    draft = drafts[0]
    assets = draft['assets']
    if len(assets) != 3 or {a['name']:a['digest'] for a in assets if a['state']=='uploaded'} != {
            k:'sha256:'+v for k,v in hashes.items()}:
        raise ValueError('上传后校验不符，保留草稿，未推送标签')
    run('git', 'tag', '-a', args.tag, '-m', f"Xutils-Portable: {draft['id']} {digest}", sha)
    print(run('git', '-c', 'push.followTags=false', 'push', '--porcelain', 'origin', ref+':'+ref))
    print('已推送套件标签，需核对 GitHub Actions 的发布结果。')


if __name__ == '__main__':
    main()
