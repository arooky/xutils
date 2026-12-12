"""按平台发布已验收的单品包。默认只预检，推送平台附注标签才触发发布。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import runpy
import subprocess
import tempfile
import time

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent
REPO = 'arooky/xutils'
API = 'repos/' + REPO
INDEX = runpy.run_path(str(HERE/'package-index.py'))
SCRIPTS = {'win-x64': 'install.ps1', 'linux-x64': 'install.sh'}


def run(*args):
    return subprocess.check_output(args, cwd=ROOT, timeout=180).decode('utf-8').strip()


def api(path, *args):
    return json.loads(run('gh', 'api', '--hostname', 'github.com', API+'/'+path, *args))


def plan(tag):
    match = re.fullmatch(r'(win-x64|linux-x64)-[0-9]{8}(?:\.[0-9]+)?', tag)
    if not match:
        raise ValueError('仅可使用平台日期标签，例如 win-x64-20261212')
    platform = match[1]
    tsv = platform + '.tsv'
    rows = INDEX['read_index'](HERE/tsv, platform)
    packages = {f'{tool}-{version}-{platform}.zip': digest
                for tool, (version, digest, source) in rows.items() if source == tag}
    if not packages:
        raise ValueError('清单中没有属于此标签的包')
    hashes = {name: hashlib.sha256((HERE/name).read_bytes()).hexdigest()
              for name in (tsv, SCRIPTS[platform])}
    hashes.update(packages)
    sums = ''.join(f'{hashes[name]}  {name}\n' for name in sorted(hashes)).encode()
    hashes['SHA256SUMS'] = hashlib.sha256(sums).hexdigest()
    return platform, hashes, sums


def validate(release, tag, sha, hashes, *, partial=False, published=False):
    if (release['tag_name'] != tag or release['target_commitish'] != sha
            or release['draft'] is not (not published) or release['prerelease'] is not False):
        raise ValueError('发行身份或状态不符')
    missing = set(hashes)
    for item in release['assets']:
        name = item['name']
        if (name not in missing or item.get('state') != 'uploaded'
                or item.get('digest') != 'sha256:' + hashes[name]):
            raise ValueError('多余、重复或校验不符的资产：' + name)
        missing.remove(name)
    if not partial and missing:
        raise ValueError('发行缺少：' + ', '.join(sorted(missing)))
    return missing


def check_ci(sha):
    runs = api('actions/workflows/ci.yml/runs?event=push&branch=master&head_sha='+sha)['workflow_runs']
    if not runs or runs[0]['head_sha'] != sha or runs[0]['conclusion'] != 'success':
        raise ValueError('该提交主干 CI 尚未通过')


def check_local(bundle, platform, hashes):
    if not bundle.is_absolute():
        raise ValueError('请提供离线目录的绝对路径')
    portable = runpy.run_path(str(HERE/'portable-release.py'))
    package = portable['package']
    for name, digest in hashes.items():
        if not name.endswith('.zip'):
            continue
        tool, version, _ = name.split('-', 2)
        path = package.no_links(bundle/'packages'/name)
        meta, payload, _ = package.read_package(path, expected_tool=tool,
            expected_version=version, expected_platform=platform, expected_hash=digest)
        portable['check_licenses'](meta, payload, (ROOT/'LICENSE').read_bytes())
        for filename, data in payload.items():
            if filename.endswith(('.md', '.txt', '.json', '.py')):
                portable['public_text'](filename, data)


def find_draft(tag, create):
    # 新建草稿的响应可能早于列表可见时间。只创建一次，只重试只读查询。
    def matches():
        return [r for r in api('releases?per_page=100') if r['tag_name'] == tag and r['draft']]

    found = matches()
    if not found:
        create()
        for delay in (0, 1, 2, 4, 8):
            if delay:
                time.sleep(delay)
            found = matches()
            if found:
                break
    if len(found) != 1:
        raise ValueError('无法唯一定位本次草稿，请检查 GitHub 后从原草稿接续')
    return found[0]


def stage(bundle, tag, platform, hashes, sums):
    sha = run('git', 'rev-parse', 'HEAD')
    ref = 'refs/tags/'+tag
    if (run('git', 'branch', '--show-current') != 'master' or run('git', 'status', '--porcelain')
            or run('git', 'remote', 'get-url', '--push', 'origin') not in
            ('https://github.com/'+REPO+'.git', 'git@github.com:'+REPO+'.git')
            or api('commits/master')['sha'] != sha):
        raise ValueError('须从与远端同步的干净主干发布')
    check_ci(sha)
    if run('git', 'ls-remote', 'origin', ref) or run('git', 'tag', '--list', tag):
        raise ValueError('标签已存在，禁止覆盖')
    repo = 'github.com/'+REPO

    def create():
        system = 'Windows x64' if platform == 'win-x64' else 'Linux x64'
        notes = (f'## {system} 单品下载\n\n各 ZIP 均可独立使用，只需选择想要的命令。'
                 '下载后核对 SHA256SUMS，解压到各自目录，保留全部依赖、许可及说明。'
                 f'也可下载本页 {SCRIPTS[platform]} 和 {platform}.tsv 放在同一目录，按'
                 f'[安装说明](https://github.com/{REPO}/blob/{sha}/docs/user/install.md)操作。\n\n'
                 '本次新增单品安装与分平台下载。工具版本、变更及运行要求见包内材料与仓库 CHANGELOG.md。'
                 '分发调整未改变工具退出码，无破坏性变更。')
        run('gh', 'release', 'create', tag, '-R', repo, '--draft', '--target', sha,
            '--title', system+' · 独立命令包 '+tag[len(platform)+1:], '--notes', notes)

    draft = find_draft(tag, create)
    missing = validate(draft, tag, sha, hashes, partial=True)
    with tempfile.TemporaryDirectory() as temp:
        checksum = Path(temp)/'SHA256SUMS'
        checksum.write_bytes(sums)
        if missing:
            paths = [checksum if n == checksum.name else
                     bundle/'packages'/n if n.endswith('.zip') else HERE/n for n in sorted(missing)]
            run('gh', 'release', 'upload', tag, '-R', repo, *paths)
    validate(api(f"releases/{draft['id']}"), tag, sha, hashes)
    run('git', 'tag', '-a', tag, '-m', f"Xutils-Packages: {draft['id']} {hashes['SHA256SUMS']}", sha)
    print(run('git', '-c', 'push.followTags=false', 'push', '--porcelain', 'origin', ref+':'+ref))


def publish(tag, hashes):
    if (os.environ.get('GITHUB_REPOSITORY') != REPO or os.environ.get('GITHUB_EVENT_NAME') != 'push'
            or os.environ.get('GITHUB_REF') != 'refs/tags/'+tag):
        raise ValueError('仅允许指定仓库平台标签工作流发布')
    sha = run('git', 'rev-parse', 'HEAD')
    if sha != os.environ.get('GITHUB_SHA'):
        raise ValueError('检出提交不符')
    check_ci(sha)
    ref = api('git/ref/tags/'+tag)['object']
    if ref['type'] != 'tag':
        raise ValueError('需要平台附注标签')
    annotation = api('git/tags/'+ref['sha'])
    binding = re.fullmatch(r'Xutils-Packages: ([1-9][0-9]*) ([a-f0-9]{64})', annotation['message'].strip())
    if (annotation['tag'] != tag or annotation['object']['type'] != 'commit'
            or annotation['object']['sha'] != sha or not binding or binding[2] != hashes['SHA256SUMS']):
        raise ValueError('标签目标或清单摘要不符')
    endpoint = 'releases/'+binding[1]
    validate(api(endpoint), tag, sha, hashes)
    result = api(endpoint, '--method', 'PATCH', '-F', 'draft=false', '-f', 'make_latest=false')
    validate(result, tag, sha, hashes, published=True)
    print(result['html_url'])


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument('--tag', required=True)
    parser.add_argument('--bundle', type=Path)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument('--stage', action='store_true', help='创建或补齐草稿，推送指定平台附注标签')
    mode.add_argument('--publish', action='store_true', help='仅供标签工作流使用')
    args = parser.parse_args()
    platform, hashes, sums = plan(args.tag)
    if args.publish:
        publish(args.tag, hashes)
    else:
        if not args.bundle:
            parser.error('本地预检和上传均须指定 --bundle')
        check_local(args.bundle, platform, hashes)
        print(f'{args.tag} 校验通过，共 {len(hashes)-3} 个独立包。', flush=True)
        if args.stage:
            stage(args.bundle, args.tag, platform, hashes, sums)
