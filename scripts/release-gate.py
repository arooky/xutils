"""只读复核已验收包与远端附注标签；本入口绝不创建或修改Release/tag。"""
import argparse
import importlib.util
import json
from pathlib import Path
import re
import subprocess
import sys

sys.dont_write_bytecode = True
spec = importlib.util.spec_from_file_location('package', Path(__file__).with_name('release-package.py'))
p = importlib.util.module_from_spec(spec)
spec.loader.exec_module(p)


def remote_tag(repo, tag, expected_sha, request):
    if not re.fullmatch(r'[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+', repo):
        raise ValueError('无效仓库身份')
    if not re.fullmatch(r'[a-z][a-z0-9]+-v'+p.SEMVER, tag) or not re.fullmatch(r'[0-9a-f]{40}', expected_sha):
        raise ValueError('无效标签或构建SHA')
    ref = request(f'repos/{repo}/git/ref/tags/{tag}')
    if ref.get('ref') != 'refs/tags/'+tag:
        raise ValueError('远端ref身份不符')
    current = ref.get('object', {})
    if current.get('type') != 'tag':
        raise ValueError('正式发布须为远端附注标签，拒绝轻量标签')
    seen, chain = set(), []
    for depth in range(32):
        object_sha = current.get('sha')
        if not re.fullmatch(r'[0-9a-f]{40}', str(object_sha)) or object_sha in seen:
            raise ValueError('远端标签对象无效或循环')
        seen.add(object_sha)
        annotation = request(f'repos/{repo}/git/tags/{object_sha}')
        if annotation.get('sha') != object_sha or depth == 0 and annotation.get('tag') != tag:
            raise ValueError('远端附注对象身份不符')
        current = annotation.get('object', {})
        chain.append(dict(tagObjectSha=object_sha, target=current))
        if current.get('type') == 'commit':
            if current.get('sha') != expected_sha:
                raise ValueError('远端标签已移动或目标不等于本次构建SHA')
            return dict(tag=tag, commit=expected_sha, tagObjectSha=chain[0]['tagObjectSha'], chain=chain)
        if current.get('type') != 'tag':
            raise ValueError('远端标签指向未知对象类型')
    raise ValueError('远端标签嵌套超限')


def verified_suite(bundle, index, tag, sha):
    # 不把普通候选当成正式发行。仅接受由本次套件标签构建的全套原件。
    rows = [x for x in index['artifacts'] if not x['historical']]
    tools = {x['tool'] for x in rows}
    if (len(tools) != 30 or len(rows) != 60 or
            {(x['tool'], x['platform']) for x in rows} != {(t, rid) for t in tools for rid in p.PLATFORMS}):
        raise ValueError('套件必须恰好覆盖 30 个工具和两个平台')
    versions = {}
    for row in rows:
        meta, files, _ = p.read_package(bundle/row['package'], expected_hash=row['sha256'])
        proof = p.loads(files['provenance.json'])
        if (row['sourceCommit'] != sha or proof.get('suiteTag') != tag or
                proof.get('ciSourceSha') != sha or proof.get('historicalUpgradeFixture') is not False or
                meta.get('releaseKind') != 'candidate' or
                versions.setdefault(row['tool'], row['version']) != row['version']):
            raise ValueError('套件来源、版本或标签与本次正式构建不符')
    return dict(indexSha256=p.sha((bundle/'index.json').read_bytes()), versions=versions, suiteTag=tag)


def verified_release(bundle, tag, sha):
    index = p.verify_bundle(bundle)
    tool, version = tag.rsplit('-v', 1)
    if tool == 'xutils':
        return verified_suite(bundle, index, tag, sha)
    rows = [row for row in index['artifacts'] if not row['historical'] and row['tool'] == tool]
    if len(rows) != 2 or {row['platform'] for row in rows} != {'win-x64', 'linux-x64'}:
        raise ValueError('正式发布必须恰好两个已验收平台包')
    for row in rows:
        if row['version'] != version or row['sourceCommit'] != sha or row['tagCommit'] != sha or row['tag'] != tag:
            raise ValueError('正式包版本/来源/标签与发布身份不符')
        meta, _, _ = p.read_package(bundle/row['package'], expected_hash=row['sha256'])
        if meta.get('releaseKind') != 'release':
            raise ValueError('候选包不能冒充正式标签包')
    return dict(indexSha256=p.sha((bundle/'index.json').read_bytes()), assets=rows)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bundle', type=Path, required=True)
    parser.add_argument('--repo', required=True)
    parser.add_argument('--tag', required=True)
    parser.add_argument('--sha', required=True)
    args = parser.parse_args()
    packages = verified_release(args.bundle, args.tag, args.sha)

    def request(endpoint):
        result = subprocess.run(['gh', 'api', endpoint], capture_output=True, encoding='utf-8', timeout=60)
        if result.returncode:
            raise RuntimeError('远端标签只读请求失败，拒绝创建Release：'+result.stderr)
        return p.loads(result.stdout)

    proof = remote_tag(args.repo, args.tag, args.sha, request)
    print(json.dumps(dict(remote=proof, packages=packages,
                         limitation='该检查与后续创建不是服务端原子事务；版本标签在发布流程触发后不得移动'), ensure_ascii=False))


if __name__ == '__main__':
    main()
