"""Urlx 三个既有目标的有界本地 fuzz；失败输入与原始双流独立保全。"""
import argparse
from datetime import datetime, timezone
import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import time

import regression as R

ROOT = Path(__file__).resolve().parents[1]
TARGETS = ('FuzzParseNoPanic', 'FuzzCodecRoundTrip', 'FuzzSetPreservesUntouched')
PACKAGE = './internal/urlx/core'
POLICY = dict(targets=list(TARGETS), default_seconds=60, maximum_seconds=120,
              minimize_seconds=20, workers=2, gomaxprocs=2, gomemlimit='256MiB',
              target_wall_extra_seconds=120, command_wall_seconds=180,
              total_command_wall_seconds=1200, stream_bytes=8*1024**2,
              cache_bytes=2*1024**3, source_bytes=64*1024**2,
              corpus_bytes=16*1024**2, corpus_files=64, sampling_seconds=0.25)


def require(value, message):
    if not value:
        raise ValueError(message)


def digest(path):
    with Path(path).open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def source_file(repo, relative):
    # Git受跟踪源码允许.gitattributes等隐藏名；证据文件继续用独立严格命名规则。
    require(isinstance(relative,str) and relative and '\\' not in relative and ':' not in relative
            and all(part not in ('','.','..') for part in relative.split('/'))
            and not PurePosixPath(relative).is_absolute(), '无效源码相对路径')
    path=repo/relative
    require(path.resolve() == repo.resolve()/relative and path.is_file(), '源码路径含链接或不是普通文件')
    return path


def selected(targets, seconds):
    targets = list(targets or TARGETS)
    require(targets and len(targets) == len(set(targets)) and all(t in TARGETS for t in targets),
            '目标必须是三个已登记全名中的不重复项')
    require(type(seconds) is int and 1 <= seconds <= POLICY['maximum_seconds'], '预算必须是1至120的整数秒，禁止无界0')
    return [t for t in TARGETS if t in targets]


def tree_size(root):
    total = 0
    for path in root.rglob('*'):
        require(not path.is_symlink(), '私有工作目录出现链接')
        if path.is_file():
            total += path.stat().st_size
    return total


def linked(path):
    return path.is_symlink() or bool(getattr(path.lstat(),'st_file_attributes',0) & 0x400)


def mutation_result(text):
    baseline = re.findall(r'gathering baseline coverage: (\d+)/(\d+) completed', text)
    starts = re.findall(r'now fuzzing with (\d+) workers', text)
    samples = re.findall(r'execs: (\d+) \([^\n]*?\), new interesting: (\d+) \(total: (\d+)\)', text)
    require(baseline and any(int(a) == int(b) and int(b) > 0 for a, b in baseline), 'baseline未完整执行')
    require(starts == [str(POLICY['workers'])], '未证明进入两个worker的真实变异阶段')
    require(samples and int(samples[-1][0]) > int(baseline[-1][1]), '没有超过baseline数量的变异执行证据')
    require('PASS' in text and not any(s in text for s in ('FAIL', 'no fuzz tests to fuzz', '[no test files]')), '目标没有成功完成')
    executions, interesting, total = map(int, samples[-1])
    return dict(baseline=int(baseline[-1][1]), workers=int(starts[0]),
                executions=executions, new_interesting=interesting, total_interesting=total)


def environment(go, work):
    env = dict(os.environ)
    for key in list(env):
        if key.startswith(('GO', 'CGO_')) or key.endswith(('_TEST_BINARY', '_TEST_HELPER')):
            env.pop(key, None)
    env.update(GOENV='off', GOTOOLCHAIN='local', GOWORK='off', GOPROXY='https://proxy.golang.org',
               GOSUMDB='sum.golang.org', CGO_ENABLED='0', GOMAXPROCS='2', GOMEMLIMIT=POLICY['gomemlimit'],
               GOPATH=str(work/'gopath'), GOMODCACHE=str(work/'mod'), GOCACHE=str(work/'build'),
               GOTMPDIR=str(work/'tmp'), TMP=str(work/'tmp'), TEMP=str(work/'tmp'), TMPDIR=str(work/'tmp'),
               PATH=str(go.parent)+os.pathsep+env.get('PATH', ''))
    return env


def remove_owned(path):
    require(path.name.startswith('urlx-') and path.resolve() == path.absolute() and not linked(path), '临时工作目录归属变化')
    entries,pending=[],[path]
    while pending:
        entry=pending.pop()
        # 先检查重解析点再枚举子级，Windows junction也不跟随。
        require(not linked(entry), '临时工作目录出现链接，保留现场')
        require(entry.is_dir() or entry.is_file(), '临时工作目录出现非普通文件，保留现场')
        entries.append(entry)
        if entry.is_dir():
            pending.extend(entry.iterdir())
    # Go模块缓存目录在Linux为只读；删除孩子需要父目录写权限及目录搜索执行位。
    # 只处理本次独占树，先恢复目录权限，再删除，不把Windows文件位套给Unix目录。
    for entry in entries:
        os.chmod(entry, stat.S_IRUSR | stat.S_IWUSR | (stat.S_IXUSR if entry.is_dir() else 0))
    shutil.rmtree(path)


def resource_check(work, out, err):
    require(out.stat().st_size+err.stat().st_size <= POLICY['stream_bytes'], '命令双流超过8MiB采样预算')
    require(tree_size(work) <= POLICY['cache_bytes'], '私有缓存/工作副本超过2GiB采样预算')
    require(tree_size(work/'source') <= POLICY['source_bytes'], '源码副本超过64MiB采样预算')
    corpus = work/'source/internal/urlx/core/testdata/fuzz'
    entries = [p for p in corpus.rglob('*') if p.is_file()] if corpus.exists() else []
    require(len(entries) <= POLICY['corpus_files'] and sum(p.stat().st_size for p in entries) <= POLICY['corpus_bytes'],
            '失败corpus超过16MiB/64文件采样预算')


def replay_succeeded(report):
    return (report.get('replay_status') == 'passed' and report.get('replay_exit_code') == 0
            and report.get('temporary_removed') is True and report.get('source_verified') is True
            and not report.get('error') and not report.get('cleanup_error'))


def load_report(evidence):
    require(evidence.is_dir() and evidence.resolve() == evidence.absolute(), '证据目录路径包含链接')
    report_path = R.safe_file(evidence, 'report.json')
    expected = R.safe_file(evidence, 'report.sha256').read_text(encoding='ascii').strip()
    require(digest(report_path) == expected, '报告哈希不符')
    report = R.read_json(report_path)
    require(report['schema'] == 1 and re.fullmatch('[0-9a-f]{40}', report['sha']), '报告格式/源码SHA不符')
    require(report['policy'] == POLICY and report['targets'] == selected(report['targets'], report['seconds']), '目标/预算策略被改写')
    files = report['files']
    require(isinstance(files, dict) and files, '原件清单为空')
    actual = {p.relative_to(evidence).as_posix() for p in evidence.rglob('*') if p.is_file()}
    require(actual == set(files) | {'report.json', 'report.sha256'}, '原件清单缺件或增加未登记文件')
    for relative, checksum in files.items():
        require(re.fullmatch('[0-9a-f]{64}', checksum), '原件hash格式错误')
        require(digest(R.safe_file(evidence, relative)) == checksum, '原件哈希不符：'+relative)
    corpus_paths = set()
    for case in report['corpus']:
        target, name = case['target'], case['name']
        require(target in report['targets'] and re.fullmatch('[0-9a-f]{16,64}', name), '失败输入目标/名称无效')
        relative = 'corpus/'+target+'/'+name
        require(case['path'] == relative and relative in files and relative not in corpus_paths,
                '失败输入路径未与唯一原件登记一致')
        corpus_paths.add(relative)
        require(case['sha'] == report['sha'] and case['run_regex'] == '^'+target+'/'+name+'$', '失败输入来源/重放选择器不符')
        path = R.safe_file(evidence, relative)
        require(case['sha256'] == files[relative] and type(case['bytes']) is int and case['bytes'] == path.stat().st_size,
                '失败输入hash/字节数不符')
    require({p for p in files if p.startswith('corpus/')} == corpus_paths, '存在未登记的失败输入原件')
    commands = {c['name']:c for c in report['commands']}
    require(len(commands) == len(report['commands']), '命令名重复')
    for name, command in commands.items():
        R.check_relative(name)
        for channel in ('stdout','stderr'):
            relative = name+'.'+channel
            require(command[channel] == relative and command[channel+'_hash'] == files.get(relative), '命令双流路径/hash不符')
    rows = {row['target']: row for row in report['results']}
    require(len(rows) == len(report['results']) and set(rows) <= set(report['targets']), '目标结果重复或未知')
    for target, row in rows.items():
        if row['status'] == 'passed':
            command = commands[target]
            raw = R.safe_file(evidence, command['stdout']).read_text(encoding='utf-8', errors='replace')
            raw += R.safe_file(evidence, command['stderr']).read_text(encoding='utf-8', errors='replace')
            require(command['exit_code'] == 0 and command['status'] == 'passed' and row['metrics'] == mutation_result(raw),
                    '成功结果与原始变异证据不符')
    require(report['ok'] == (set(rows) == set(report['targets']) and all(r['status'] == 'passed' for r in rows.values())
                             and not report.get('error') and report.get('temporary_removed') is True), '总体结果与逐目标结果不符')
    return report


def run(repo, go, cache, output, targets=None, seconds=60, replay=None):
    targets = selected(targets, seconds)
    require(go.is_file(), 'Go可执行文件不存在')
    require(repo.is_dir() and cache.is_dir(), '仓库和任务缓存父目录必须存在')
    require(not output.exists(), '证据目录必须全新')
    output.mkdir(parents=True)
    work = Path(tempfile.mkdtemp(prefix='urlx-', dir=cache))
    for name in ('source', 'tmp', 'gopath', 'mod', 'build', 'artifacts'):
        (work/name).mkdir()
    env = environment(go, work)
    deadline = time.monotonic()+POLICY['total_command_wall_seconds']
    expected_go = json.loads((ROOT/'scripts/go-quality.json').read_text(encoding='utf-8'))['goVersion']
    report = dict(schema=1, ok=False, sha='0'*40, started=datetime.now(timezone.utc).isoformat(),
                  policy=POLICY, targets=targets, seconds=seconds, commands=[], results=[], corpus=[],
                  source_files={}, go=dict(path=str(go), sha256=digest(go), expected=expected_go),
                  environment={k:env[k] for k in ('GOENV','GOTOOLCHAIN','GOWORK','GOPROXY','GOSUMDB','CGO_ENABLED','GOMAXPROCS','GOMEMLIMIT')},
                  temporary=str(work), replay=bool(replay))
    original_corpus = {t:set() for t in TARGETS}

    def command(name, argv, cwd, limit=180):
        remaining = deadline-time.monotonic()
        require(remaining > 0, '1200秒受控命令总wall预算耗尽')
        row = dict(name=name, argv=[str(a) for a in argv], cwd=str(cwd), status='failed', exit_code=None,
                   wall_seconds=round(min(limit, remaining), 3), stdout=name+'.stdout', stderr=name+'.stderr')
        report['commands'].append(row)
        out, err = output/row['stdout'], output/row['stderr']
        start = time.monotonic()
        sampled = [0.0]
        def guard():
            require(out.stat().st_size+err.stat().st_size <= POLICY['stream_bytes'], '命令双流超过8MiB采样预算')
            if time.monotonic()-sampled[0] >= 1:
                resource_check(work, out, err)
                sampled[0] = time.monotonic()
        try:
            with out.open('xb') as stdout, err.open('xb') as stderr:
                row['status'], row['exit_code'] = R.execute(row['argv'], row['wall_seconds'], stdout, stderr, env, cwd=cwd, guard=guard)
            # 退出后的强制采样不经过一秒节流，包含快速退出进程产生的文件。
            resource_check(work, out, err)
        except (OSError, ValueError, subprocess.SubprocessError):
            row['status'] = 'failed'
            raise
        finally:
            row['elapsed_seconds'] = round(time.monotonic()-start, 3)
            row['stdout_hash'], row['stderr_hash'] = digest(out), digest(err)
        print(name+': '+row['status'], file=sys.stderr, flush=True)
        return row, out.read_text(encoding='utf-8', errors='replace')+err.read_text(encoding='utf-8', errors='replace')

    def checked(name, argv, cwd, limit=180):
        row, text = command(name, argv, cwd, limit)
        require(row['status'] == 'passed', name+'失败；查看原始双流')
        return text.strip()

    def preserve(target):
        corpus = work/'source/internal/urlx/core/testdata/fuzz'/target
        if not corpus.exists():
            return
        for entry in sorted(corpus.iterdir()):
            require(entry.is_file() and not entry.is_symlink(), '失败corpus出现非普通文件')
            relative = 'corpus/'+target+'/'+entry.name
            if entry.name in original_corpus[target]:
                continue
            if any(c['path'] == relative for c in report['corpus']):
                require(digest(output/relative) == digest(entry), '已保全corpus被改写')
                continue
            # 越界时保留整个临时树并明确失败，不截断原输入冒充完整保全。
            require(len(report['corpus']) < POLICY['corpus_files'] and
                    sum(c['bytes'] for c in report['corpus'])+entry.stat().st_size <= POLICY['corpus_bytes'], '失败corpus超出保全预算')
            dest = output/relative
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(entry, dest)
            report['corpus'].append(dict(target=target, name=entry.name, path=relative,
                                         sha=report['sha'], bytes=entry.stat().st_size, sha256=digest(dest),
                                         run_regex='^'+target+'/'+entry.name+'$'))

    try:
        require(not checked('source-status', ['git','status','--porcelain=v1','--untracked-files=all'], repo,30), '要求已提交的干净工作树')
        report['sha'] = checked('source-sha', ['git','rev-parse','HEAD'], repo,30)
        source_files = checked('source-files', ['git','ls-files','xutils-go'], repo,30).splitlines()
        require(source_files and 'xutils-go/go.mod' in source_files, '不是含Urlx的Go仓库')
        size = 0
        for relative in source_files:
            source = source_file(repo, relative)
            size += source.stat().st_size
            require(size <= POLICY['source_bytes'], '源码副本超过64MiB预算')
            dest = work/'source'/Path(relative).relative_to('xutils-go')
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(source, dest)
            report['source_files'][relative] = digest(source)
        for name in ('urlx-fuzz.py','regression.py','go-quality.json'):
            path = ROOT/'scripts'/name
            report['source_files']['scripts/'+name] = digest(path)
        for target in TARGETS:
            corpus = work/'source/internal/urlx/core/testdata/fuzz'/target
            if corpus.exists():
                original_corpus[target] = {p.name for p in corpus.iterdir()}
        actual = json.loads(checked('go-environment',[go,'env','-json','GOOS','GOARCH','GOVERSION','CGO_ENABLED'],work/'source'))
        require(actual['GOVERSION'] == expected_go, 'Go固定版本不符')
        require(actual['GOOS'] == ('windows' if os.name == 'nt' else sys.platform) and actual['GOARCH'] == 'amd64', '必须在Windows/Linux x64原生平台实跑')
        report['go']['actual'] = actual
        checked('modules-download',[go,'mod','download'],work/'source')
        checked('modules-verify',[go,'mod','verify'],work/'source')
        discovered = checked('targets',[go,'test','-p=2','-list','^Fuzz',PACKAGE],work/'source')
        require(set(re.findall(r'^Fuzz\w+$',discovered,re.M)) == set(TARGETS), '目标集合缺失或意外变化，不能零目标通过')
        if replay:
            require(report['sha'] == replay['sha'], '重放必须检出原受验SHA')
            target, name = replay['case']['target'], replay['case']['name']
            dest = work/'source/internal/urlx/core/testdata/fuzz'/target/name
            dest.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(replay['file'],dest)
            row, _ = command('replay',[go,'test','-p=2','-count=1','-v','-run=^'+target+'/'+name+'$',PACKAGE],work/'source')
            preserve(target)
            report['replay_exit_code'] = row['exit_code']
            report['replay_status'] = row['status']
            report['replay_note'] = '确定性单例重放结果；不属于覆盖引导变异成功报告'
        else:
            for target in targets:
                result = dict(target=target,status='failed')
                report['results'].append(result)
                try:
                    binary = work/'artifacts'/(target+('.exe' if os.name == 'nt' else '.test'))
                    row, text = command(target,[go,'test','-p=2','-count=1','-o',binary,'-run=^$','-fuzz=^'+target+'$',
                                                '-fuzztime='+str(seconds)+'s','-fuzzminimizetime=20s','-parallel=2',
                                                '-timeout='+str(seconds+60)+'s',PACKAGE],work/'source',seconds+120)
                    preserve(target)
                    if binary.is_file():
                        result['test_binary'] = dict(sha256=digest(binary),bytes=binary.stat().st_size,
                                                     temporary_path=str(binary),retained=False)
                    require(row['status'] == 'passed', target+'失败；查看原始双流及corpus')
                    result['metrics'] = mutation_result(text)
                    result['status'] = 'passed'
                except (OSError, ValueError, subprocess.SubprocessError) as error:
                    preserve(target)
                    result['error'] = str(error)
        require(report['source_files'] == {p:digest(repo/p) for p in report['source_files']}, '运行期间源码/驱动变化')
        require(checked('final-sha',['git','rev-parse','HEAD'],repo,30) == report['sha'], '运行期间提交变化')
        require(not checked('final-status',['git','status','--porcelain=v1','--untracked-files=all'],repo,30), '运行后工作树发生变化')
        report['source_verified'] = True
    except (OSError, ValueError, TypeError, KeyError, subprocess.SubprocessError, KeyboardInterrupt) as error:
        report['error'] = str(error)
    finally:
        try:
            # 所有失败输入先保全；若失败保全超限，保留原树供恢复，不能删失。
            for target in targets:
                existing = {c['name'] for c in report['corpus'] if c['target'] == target}
                corpus = work/'source/internal/urlx/core/testdata/fuzz'/target
                require(not corpus.exists() or all(p.name in existing | original_corpus[target] for p in corpus.iterdir()), '存在尚未保全的corpus，保留原临时树')
            remove_owned(work)
            report['temporary_removed'] = True
        except (OSError, ValueError) as error:
            report['cleanup_error'] = str(error)
            report['error'] = report.get('error',str(error))
        report['ok'] = bool(not report.get('error') and report.get('temporary_removed') and
                            len(report['results']) == len(targets) and all(r['status']=='passed' for r in report['results']))
        report['finished'] = datetime.now(timezone.utc).isoformat()
        report['files'] = {p.relative_to(output).as_posix():digest(p) for p in output.rglob('*') if p.is_file()}
        report_path = output/'report.json'
        report_path.write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding='utf-8')
        (output/'report.sha256').write_text(digest(report_path)+'\n',encoding='ascii')
    return report


def main():
    parser = argparse.ArgumentParser(description='Urlx三个既有目标的有界本地fuzz；不触发CI。')
    sub = parser.add_subparsers(dest='action',required=True)
    def running(command):
        command.add_argument('--repo',type=Path,default=ROOT)
        for name in ('go','cache','output'):
            command.add_argument('--'+name,type=Path,required=True)
    running(sub.add_parser('run',help='真实变异；默认三个目标各60秒'))
    execute = sub.choices['run']
    execute.add_argument('--target',action='append',choices=TARGETS)
    execute.add_argument('--seconds',type=int,default=60)
    sub.add_parser('verify',help='复查报告和原件；失败运行仍返回非零').add_argument('--evidence',type=Path,required=True)
    again = sub.add_parser('replay',help='在原受验SHA确定性执行一个失败corpus，不继续变异')
    running(again)
    again.add_argument('--evidence',type=Path,required=True)
    again.add_argument('--case',required=True,help='目标名/corpus文件名')
    args = parser.parse_args()
    try:
        if args.action == 'verify':
            report = load_report(args.evidence.absolute())
        elif args.action == 'run':
            selected(args.target,args.seconds)
            report = run(*(p.absolute() for p in (args.repo,args.go,args.cache,args.output)),args.target,args.seconds)
        else:
            original = load_report(args.evidence.absolute())
            cases = [c for c in original['corpus'] if c['target']+'/'+c['name'] == args.case]
            require(len(cases) == 1,'未知或重复的失败输入')
            case = cases[0]
            report = run(*(p.absolute() for p in (args.repo,args.go,args.cache,args.output)),[case['target']],1,
                         replay=dict(sha=original['sha'],case=case,file=R.safe_file(args.evidence.absolute(),case['path'])))
            print(json.dumps(dict(ok=replay_succeeded(report), replay_exit_code=report.get('replay_exit_code'),
                                  error=report.get('error')),ensure_ascii=False))
            return 0 if replay_succeeded(report) else 1
        print(json.dumps(dict(ok=report['ok'],sha=report['sha'],results=report['results'],error=report.get('error')),ensure_ascii=False))
        return 0 if report['ok'] else 1
    except (OSError,ValueError,TypeError,KeyError) as error:
        print(str(error),file=sys.stderr)
        return 1


if __name__ == '__main__':
    sys.exit(main())
