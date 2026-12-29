"""在私有夹具中逐组验证工具组合，按退出码截断失败路径，只保存不含原始输出的摘要。"""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import tempfile


class Failure(Exception):
    """只传入脚本内固定的检查说明。"""


class Blocked(Exception):
    """当前环境不满足前置条件。"""


def require(condition, message):
    if not condition:
        raise Failure(message)


class Chain:
    def __init__(self, folder, cwd, steps):
        self.bin = folder
        self.cwd = cwd
        self.steps = steps
        self.phase = '准备'
        self.env = {k: os.environ[k] for k in ('SystemRoot', 'COMSPEC', 'WINDIR', 'PATHEXT') if k in os.environ}
        self.env.update(NO_COLOR='1', HOME=str(cwd), USERPROFILE=str(cwd), TEMP=str(cwd), TMP=str(cwd),
                        TMPDIR=str(cwd), LANG='C.UTF-8', PATH=str(Path(sys.executable).parent),
                        GIT_CONFIG_NOSYSTEM='1', GIT_CONFIG_GLOBAL=os.devnull, GIT_TERMINAL_PROMPT='0')

    def write(self, name, data):
        (self.cwd / name).write_bytes(data.encode('utf-8') if isinstance(data, str) else data)

    def invoke(self, name, *args, code=0, data=b'', hidden=()):
        if name == 'git':
            program = self.git
        else:
            program = self.bin / (name + ('.exe' if os.name == 'nt' else ''))
            require(program.is_file() and not program.is_symlink() and program.resolve().parent == self.bin,
                    '程序缺失或指向指定目录之外')
        result = subprocess.run([program, *args], cwd=self.cwd, env=self.env,
                                capture_output=True, input=data, timeout=20)
        self.steps.append(dict(phase=self.phase, tool=name, exitCode=result.returncode, expected=code))
        require(not any(value in result.stdout or value in result.stderr for value in hidden),
                '结果或诊断含有应隐藏的字段值')
        if name in ('ownx', 'pidofx', 'proctree') and result.returncode == 5:
            raise Blocked('系统拒绝观察本次练习进程')
        require(result.returncode == code, '退出码不符合预期')
        if code == 0:
            require(not result.stderr, '成功时出现意外诊断')
        return result.stdout

    def machine(self, name, *args, code=0, data=b'', hidden=()):
        raw = self.invoke(name, *args, '--json', code=code, data=data, hidden=hidden)
        row = json.loads(raw.decode('utf-8'))
        require(row['tool'] == name and row['ok'] is (code == 0), '工具身份或成功状态错误')
        return row['result']

    def upstream_failure(self, tool, *args, code, machine=False, hidden=()):
        # 负例严格匹配预期退出码，阻止意外成功或其他类别的失败被接受。
        self.phase = '上游负例'
        start = len(self.steps)
        output = (self.machine(tool, *args, code=code, hidden=hidden) if machine
                  else self.invoke(tool, *args, code=code))
        require(len(self.steps) == start + 1 and self.steps[-1]['exitCode'] != 0, '上游故障未被截断')
        self.phase = '正常链路'
        return output

    def source_files(self):
        self.git = shutil.which('git')
        if not self.git:
            raise Blocked('未找到本机 Git')
        self.env['PATH'] = str(Path(self.git).absolute().parent)
        self.invoke('git', 'init', '-q', '-b', 'daily')
        self.write('remove.txt', '待删除\n')
        self.write('rename.txt', '原名\n')
        for index in (1, 2):
            self.write('app source.txt', f'第 {index} 版\n下一行\n')
            if index == 2:
                self.write('中文.txt', '测试\n')
            self.invoke('git', 'add', '--', '.')
            self.invoke('git', '-c', 'user.name=Demo', '-c', 'user.email=demo@example.invalid',
                        'commit', '-qm', f'demo-{index}')
        flags = ('--files-only', '--net', '--existing', '-0', '--range')
        for options, code in [((*flags, 'missing..HEAD'), 3),
                              (('--staged', '--unstaged', '--files-only', '-0'), 2)]:
            self.phase = '上游负例'
            start = len(self.steps)
            self.file_list(options, {}, code=code)
            require(len(self.steps) == start + 1, '错误清单启动了下游检查')
        self.phase = '正常链路'
        self.file_list((*flags, 'HEAD~1..HEAD'), {'app source.txt': 2, '中文.txt': 1})
        selected = self.machine('gitrecent', '--net', '--range', 'HEAD~1..HEAD', '--status', 'A')
        added = self.invoke('gitrecent', *flags, 'HEAD~1..HEAD', '--status', 'A')
        require([c['path'] for c in selected['changes']] == ['中文.txt']
                and added == '中文.txt\0'.encode(), '结构化变化与实际清单不一致')
        for source in ('staged', 'unstaged', 'untracked'):
            self.file_list(('--' + source, '--files-only', '-0'), {})

        staged = '{"msg":"索引"}\n'.encode()
        self.write('app source.txt', staged)
        self.invoke('git', 'add', '--', 'app source.txt')
        self.invoke('git', 'mv', 'rename.txt', 'new name.txt')
        self.invoke('git', 'rm', '-q', '--', 'remove.txt')
        self.write('app source.txt', '{"msg":"磁盘"}\r\n{"msg":"第二行"}\r\n{"msg":"第三行"}')
        self.write('中文.txt', '仅工作树\n第二行\n')
        self.write('未跟踪 文件.txt', '新文件\n')
        require(self.invoke('git', 'show', ':app source.txt') == staged, '索引样本错误')
        cases = [
            ('staged', ('--renames',), [('M', 'app source.txt'), ('R', 'new name.txt'), ('D', 'remove.txt')],
             {'app source.txt': 3, 'new name.txt': 1}),
            ('unstaged', (), [('M', 'app source.txt'), ('M', '中文.txt')], {'app source.txt': 3, '中文.txt': 2}),
            ('untracked', (), [('?', '未跟踪 文件.txt')], {'未跟踪 文件.txt': 1}),
        ]
        for source, options, changes, files in cases:
            args = ('--' + source, *options)
            result = self.machine('gitrecent', *args)
            require(result['source'] == source and result['change_count'] == len(changes)
                    and [(c['status'], c['path']) for c in result['changes']] == changes, '变更来源或状态不符')
            if source == 'staged':
                rename = result['changes'][1]
                require(rename['old_path'] == 'rename.txt' and rename['similarity'] == 100, '未识别改名')
                deleted = self.invoke('gitrecent', *args, '--status', 'D', '--files-only', '-0')
                require(deleted == b'remove.txt\0', '未保留删除前的路径')
            self.file_list((*args, '--existing', '--files-only', '-0'), files)

        self.phase = '暂存内容阻断'
        start = len(self.steps)
        self.staged_content('未跟踪 文件.txt', b'', code=4)
        require(len(self.steps) == start + 1, '索引中没有该文件时仍启动了检查')
        utf16 = b'\xff\xfe' + '{"msg":"索引"}\n'.encode('utf-16le')
        self.write('编码.jsonl', utf16)
        self.invoke('git', 'add', '--', '编码.jsonl')
        start = len(self.steps)
        self.staged_content('编码.jsonl', utf16, encoding_code=1)
        require([s['tool'] for s in self.steps[start:]] == ['gitrecent', 'encx'], '编码错误后仍继续检查')
        self.phase = '暂存内容检查'
        self.staged_content('app source.txt', staged)
        self.write('empty.txt', b'')
        self.invoke('git', 'add', '--', 'empty.txt')
        self.write('intent.txt', '仍未暂存\n')
        self.invoke('git', 'add', '-N', '--', 'intent.txt')
        raw = self.invoke('gitrecent', '--staged-content', 'empty.txt')
        require(raw == b'' and self.machine('linex', '-', data=raw)['lines'] == 0, '已暂存的空文件应为零行')
        self.phase = '暂存内容阻断'
        start = len(self.steps)
        self.staged_content('intent.txt', b'', code=4)
        require(len(self.steps) == start + 1, '只有添加意向时不可按空文件启动下游')
        misuse = self.invoke('gitrecent', 'app source.txt', '--json', code=3)
        error = json.loads(misuse)['error']
        require(error['code'] == 'not_a_directory' and 'gitrecent -- README.md' in error['message'],
                '文件被误作仓库时应给出 -- 路径筛选示例')

    def staged_content(self, path, expected, code=0, encoding_code=0):
        raw = self.invoke('gitrecent', '--staged-content', path, code=code)
        require(raw == expected, '暂存内容字节不符或错误时有部分输出')
        if self.steps[-1]['exitCode']:
            return
        # 这里是同一个索引对象的内容，只有路径清单才用 --files0-from。
        entry, = self.machine('encx', '--expect-encoding', 'utf-8', '-', data=raw, code=encoding_code)['files']
        if self.steps[-1]['exitCode']:
            require(entry['error']['code'] == 'expect_mismatch', '编码不符未被识别')
            return
        require(entry['ok'] and entry['valid_utf8'] and not entry['binary'] and entry['size'] == len(raw),
                '未按暂存字节检查编码')
        lines = self.machine('linex', '-', data=raw)
        require(lines['files'] == lines['lines'] == 1 and not lines['errors'], '暂存内容应只有一行')
        report = self.machine('jsoncheck', '--input-format', 'jsonl', '--quality', '--duplicate-keys',
                              '--assert', 'string:/msg', '-', data=raw, hidden=('索引'.encode(),))
        require(report['records'] == report['valid'] == 1, '暂存内容应只有一条有效消息')

    def file_list(self, args, expected, code=0):
        raw = self.invoke('gitrecent', *args, code=code)
        if self.steps[-1]['exitCode']:
            require(not raw, '失败时输出了部分路径')
            return
        require(raw == ''.join(p + '\0' for p in expected).encode(), 'NUL 清单与预期路径不符')
        encoded = self.machine('encx', '--files0-from', '-', data=raw)['files']
        require([f['path'] for f in encoded] == list(expected) and
                all(f['ok'] and f['valid_utf8'] and not f['binary']
                    and f['size'] == (self.cwd / f['path']).stat().st_size for f in encoded),
                '未按原始清单检查磁盘文本')
        lines = self.machine('linex', '--files0-from', '-', data=raw)
        require(lines['files'] == len(expected) and lines['lines'] == sum(expected.values()) and not lines['errors']
                and {f['path']: f['lines'] for f in lines['items']} == expected, '磁盘文件或逐文件行数错误')

    def build(self):
        artifact = b'{"version":2,"ok":true}\n'
        self.write('expected.json', '{"version":1,"ok":false}')
        self.write('artifact.json', artifact)
        flags = ('--stable-for', '100ms', '--interval', '25ms', '--timeout')
        missing = self.upstream_failure('waitx', 'file', 'missing.json', *flags, '150ms', code=124, machine=True)
        require(not missing['satisfied'], '缺失的产物被判为就绪')
        stable = self.machine('waitx', 'file', 'artifact.json', *flags, '3s')
        require(stable['satisfied'] and stable['stable_for_ms'] == 100 and stable['attempts'] >= 2,
                '产物没有通过连续稳定观察')
        report = self.machine('hashx', 'hash', 'artifact.json')
        require(report['algorithm'] == 'sha256' and len(report['files']) == 1
                and report['files'][0]['hash'] == hashlib.sha256(artifact).hexdigest(), '产物摘要不一致')
        checked = self.machine('jsoncheck', '--baseline', 'expected.json', 'artifact.json')
        require(checked['equal'] and not checked['changes'], '产物结构不一致')

    def record(self):
        self.upstream_failure('runx', 'show', 'missing', machine=True, code=4)
        program = 'print(\'{"msg":"ok","service":"api"}\');print(\'{"msg":"ok","service":"api"}\');print(\'{"msg":"ok","service":"worker"}\')'
        self.invoke('runx', '--context', '--out', 'record', '--', sys.executable, '-I', '-c', program)
        context = self.machine('runx', 'show', 'record')['context']
        platform = {'win32': 'windows', 'linux': 'linux', 'darwin': 'macos'}.get(sys.platform, 'other')
        require(context['platform'] == platform
                and context['path_source'] in ('explicit_path', 'process_image')
                and Path(context['working_directory']).samefile(self.cwd), '执行上下文缺失或来源不符')
        program_name = Path(sys.executable).name
        spec = dict(schema='driftx.requirements.v1', tools=[dict(name=program_name)],
                    path=[dict(entry=self.env['PATH'], state='present')])
        self.write('requirements.json', json.dumps(spec))
        verified = self.machine('driftx', 'verify', 'requirements.json')
        require(verified['satisfied'] and verified['failed'] == 0, '程序或 PATH 要求未满足')
        selected = self.machine('whichx', program_name)['selected']
        require(Path(selected).samefile(sys.executable) and Path(context['executable_path']).samefile(selected),
                '当前解析命令与受控执行记录不符')
        raw = self.invoke('runx', 'output', 'record', '--stream', 'stdout', '--raw')
        report = self.checked_stats(raw)
        field = report['stats']['by_field']
        require(field['groups'] == [dict(type='string', value='api', count=2)]
                and field['omitted'] == 1 and report['matched'] == 3, '日志分组或匹配计数错误')
        periods = ('--compare-window', '2026-01-01/2026-01-02', '--compare-window', '2026-01-02/2026-01-03')
        compared = self.machine('logx', '--input-format', 'jsonl', '--stats', *periods, '-', data=raw)
        require(compared['stats']['comparison']['untimed'] == 3, '不能为无时间记录推定日期')
        self.write('vars.txt', 'XM_CHANGE\n')
        snapshots = ('before.json', 'after.json')
        for i, state in enumerate(snapshots):
            self.env['XM_CHANGE'] = '' if i == 0 else 'private-example'
            self.invoke('driftx', 'snapshot', '--scope', 'env', '--env-state-only', '--vars-file', 'vars.txt', state)
        delta = self.invoke('driftx', 'diff', '--scope', 'env', '--env-state-only', *snapshots, '--json', code=1)
        self.write('delta.json', delta)
        resolution = self.invoke('whichx', '--json', program_name)
        self.write('choice.json', resolution)
        self.invoke('runx', '--context', '--out', 'by-name', '--', program_name, '-I', '-c', 'print("ok")')
        detail = self.machine('runx', 'compare', 'by-name', 'by-name', '--drift-report', 'delta.json',
                              '--which-before', 'choice.json', '--which-after', 'choice.json',
                              hidden=(b'private-example', b'XM_CHANGE'))['diagnostics']
        require(not detail['drift']['identical'] and not detail['resolution']['selected_changed'],
                '环境差异和相同解析结果未分开报告')
        self.shadowing()
        self.blank_record()
        self.quality()

    def checked_stats(self, raw, code=0):
        quality = self.machine('jsoncheck', '--input-format', 'jsonl', '--quality', '--duplicate-keys',
                               '--assert', 'string:/service', '--assert', 'string:/msg', '-', data=raw, code=code)
        if self.steps[-1]['exitCode']:
            return quality
        return self.machine('logx', '--input-format', 'jsonl', '--stats', '--group-by', 'service',
                            '--top', '1', '-', data=raw)

    def blank_record(self):
        self.phase = '检查原始 JSONL 的空行'
        events = (b'{"msg":"one","service":"api"}', b'{"msg":"two","service":"api"}')
        for name, sep in [('blank', b'\n\n'), ('clean', b'\n')]:
            source = sep.join(events) + b'\n'
            program = f'import sys;sys.stdout.buffer.write({source!r})'
            self.invoke('runx', '--out', name, '--', sys.executable, '-I', '-c', program)
            raw = self.invoke('runx', 'output', name, '--stream', 'stdout', '--raw')
            require(raw == source, '导出的日志改变了原始行边界')
            if name == 'blank':
                output = self.invoke('jsoncheck', '--input-format', 'jsonl', '--json', '-', data=raw, code=1)
                rows = [json.loads(line) for line in output.splitlines()]
                require([r['result']['record_line'] for r in rows] == [1, 2, 3]
                        and [r['ok'] for r in rows] == [True, False, True]
                        and rows[1]['error']['code'] == 'invalid_json', '逐行检查没有指出第二行错误')
                # 独立对照，证明直接统计会漏掉空行。随后走严格检查路径。
                direct = self.machine('logx', '--input-format', 'jsonl', '--stats', '-', data=raw)
                require(direct['matched'] == 2, '跳过空行后应只读到两条事件')
                start = len(self.steps)
                quality = self.checked_stats(raw, code=1)
                require([s['tool'] for s in self.steps[start:]] == ['jsoncheck']
                        and quality['invalid'] == 1 and quality['samples'][0]['record_line'] == 2,
                        '整批校验失败时必须停止统计并指出空行')
            else:
                stats = self.checked_stats(raw)
                require(stats['matched'] == 2 and stats['stats']['by_field']['groups'] ==
                        [dict(type='string', value='api', count=2)], '统计输入应为通过检查的两条原始事件')

    def shadowing(self):
        self.phase = '同名程序遮蔽'
        suffix = '.exe' if os.name == 'nt' else ''
        name = 'local-probe' + suffix
        dirs = [self.cwd / '甲 目录', self.cwd / '乙 目录']
        for folder, tool in zip(dirs, ('whichx', 'jsoncheck')):
            folder.mkdir()
            source = self.bin / (tool + suffix)
            require(source.is_file() and not source.is_symlink() and source.resolve().parent == self.bin,
                    '同名程序来源无效')
            shutil.copy(source, folder / name)
        # 尚无旧快照时，可验证当前要求，但不能据此推断曾经的选择。
        self.env['PATH'] = os.pathsep.join(map(str, dirs))
        spec = dict(schema='driftx.requirements.v1', tools=[dict(name=name)],
                    path=[dict(entry=str(dirs[0]), state='present')])
        self.write('project.json', json.dumps(spec))
        require(self.machine('driftx', 'verify', 'project.json')['satisfied'], '无基线时未能只读检查项目要求')
        self.write('lookup.json', json.dumps(dict(path=self.env['PATH'])))
        for side, order, tool in [('left', dirs, 'whichx'), ('right', dirs[::-1], 'jsoncheck')]:
            self.env['PATH'] = os.pathsep.join(map(str, order))
            self.invoke('driftx', 'snapshot', '--scope', 'path', side + '-path.json')
            lookup = self.invoke('whichx', '-a', '--json', name)
            self.write(side + '-choice.json', lookup)
            choice = json.loads(lookup)['result']
            require(Path(choice['selected']).samefile(order[0] / name)
                    and [Path(c['path']) for c in choice['candidates']] == [d / name for d in order],
                    '查找候选与私有 PATH 顺序不一致')
            self.invoke('runx', '--context', '--out', side, '--', name, '--version')
            output = self.invoke('runx', 'output', side, '--stream', 'stdout', '--raw')
            require(output == self.invoke(tool, '--version'), '执行记录没有命中预期程序')
        delta = self.invoke('driftx', 'diff', '--scope', 'path', 'left-path.json', 'right-path.json',
                            '--json', code=1)
        self.write('path-delta.json', delta)
        result = self.machine('runx', 'compare', 'left', 'right', '--byte-diff', '--drift-report', 'path-delta.json',
                              '--which-before', 'left-choice.json', '--which-after', 'right-choice.json',
                              code=1, hidden=(b'local-probe', b'whichx ', b'jsoncheck '))
        drift = result['diagnostics']['drift']
        lookup = result['diagnostics']['resolution']
        require(drift['path_reordered'] and drift['path_changed'] and not drift['identical']
                and drift['path_added'] == drift['path_removed'] == 0, '没有识别 PATH 的纯顺序变化')
        require(lookup['selected_changed'] and not result['argv_changed'] and result['stdout']['content_changed']
                and result['stdout']['byte_diff']['first_changed_offset'] == 0
                and not result['stderr']['content_changed'] and result['stderr']['byte_diff']['first_changed_offset'] is None
                and all(lookup[k]['candidate_count'] == 2 and lookup[k]['path_index'] == 1
                        for k in ('before', 'after')), '未识别遮蔽导致的选中路径变化')
        # 当前已切换到第二个 PATH，只有原始字符串可作为 whichx 的查询输入。
        rejected = json.loads(self.invoke('whichx', '--env', 'left-path.json', name, '--json', code=3))
        require(rejected['error']['code'] == 'invalid_env_file' and 'PATH 原始字符串' in rejected['error']['message']
                and '甲 目录' not in rejected['error']['message'] and rejected['result'] is None,
                '误传目录数组时应说明输入格式，不能回显目录内容')
        previous = self.machine('whichx', '--env', 'lookup.json', name)
        require(Path(previous['selected']).samefile(dirs[0] / name), 'PATH 原文未选中第一份副本')
        self.invoke('runx', '--out', 'blind', '--', name, '--version')
        blind = self.machine('runx', 'compare', 'left', 'blind', '--drift-report', 'path-delta.json',
                             '--which-before', 'left-choice.json', '--which-after', 'right-choice.json', code=1)
        require(blind['context']['after_source'] is None and blind['context']['executable_path_changed'] is None
                and blind['diagnostics']['resolution']['after']['matches_recorded_path'] is None
                and blind['diagnostics']['drift']['tool_changes'] is None
                and blind['diagnostics']['drift']['env_changes'] is None,
                '未采集的路径或环境不能从离线报告补齐')

    def quality(self):
        self.phase = '检查请求规则和分组统计'
        raw = (Path(__file__).resolve().parents[2] / 'xutils-go/internal/logx/cli/testdata/requests.jsonl').read_bytes()
        require(raw.endswith(b'\n'), '日志样本缺少末尾换行')
        assertions = ['string:/service', 'number:/status', 'string:/msg']
        rules = dict(schema='jsoncheck.rules.v1', assertions=assertions, duplicate_keys=True)
        self.write('质量 规则.json', json.dumps(rules))
        request_rules = dict(rules, min_records=1, non_empty=['/msg'], enums={'/service': ['api', 'web']})
        self.write('requests.rules.json', json.dumps(request_rules))
        self.write('bad-rules.json', json.dumps({**rules, 'extra': 'hidden-rule'}))
        check = ('--input-format', 'jsonl', '--quality')
        inline = ('--duplicate-keys', *(arg for item in assertions for arg in ('--assert', item)))
        file = ('--rules', '质量 规则.json')
        requests = ('--rules', 'requests.rules.json')
        hidden = (b'hidden-rule', b'hidden-msg', b'hidden-time', b'hidden-key', b'hidden-service')

        def process(data, options, code=0, log_code=0):
            report = self.machine('jsoncheck', *check, *options, '-', data=data, code=code, hidden=hidden)
            if self.steps[-1]['exitCode']:
                return report
            args = ('--input-format', 'jsonl', '--stats', '--group-by', 'service')
            expected = [dict(values=[dict(type='string', value=s), dict(type='number', value=n)], count=c)
                        for s, n, c in [('api', '503', 2), ('api', '200', 1), ('web', '503', 1)]]
            for top, flags in [(None, ()), (1, ('--top', '1'))]:
                stats = self.machine('logx', *args, '--group-with', 'status', *flags, '-',
                                     data=data, code=log_code, hidden=hidden)
                if self.steps[-1]['exitCode']:
                    require(stats is None, '失败时交付了部分统计')
                    return report
                pair = stats['stats']['by_pair']
                require(stats['matched'] == 4 and stats['events'] == [] and pair['fields'] == ['service', 'status']
                        and pair['distinct'] == 3 and pair['top'] == top and pair['groups'] == expected[:top]
                        and pair['omitted'] == (2 if top else 0), '双字段排名或未展示命中数不符')

            stats = self.machine('logx', *args, '--ratio-field', 'status=503', '-', data=data, hidden=hidden)
            field = stats['stats']['by_field']
            require(stats['matched'] == 4 and stats['events'] == [] and field['field'] == 'service'
                    and field['ratio_key'] == 'status' and field['distinct'] == 2 and field['omitted'] == 0
                    and field['groups'] == [
                        dict(type='string', value='api', count=3, ratio_count=2, ratio_pct=66.67),
                        dict(type='string', value='web', count=1, ratio_count=1, ratio_pct=100),
                    ], '各服务的 503 次数、组内总数或百分比不符')
            return report

        def tools_since(start):
            return [step['tool'] for step in self.steps[start:]]

        self.phase = '质量检查阻断'
        for bad, pointer, problem in [
            (b'{"msg":"hidden-msg","service":"api"}', '/status', 'missing'),
            (b'{"msg":"ok","service":"api","status":null}', '/status', 'null'),
            (b'{"msg":"ok","service":"api","status":"503"}', '/status', 'string'),
            (b'{"service":"api","status":503}', '/msg', 'missing'),
            (b'{"service":"api","status":503,"msg":null}', '/msg', 'null'),
            (b'{"service":"api","status":503,"msg":123}', '/msg', 'number'),
            (b'{"service":"api","status":503,"msg":"hidden-msg","msg":"ok"}', None, 'duplicate_keys'),
            (b'{"service":"api","status":503,"msg":"ok","hidden-key":0,"hidden-key":1}', None, 'duplicate_keys'),
            (b'{"msg":"hidden-msg",!', None, 'invalid_json'),
        ]:
            start = len(self.steps)
            data = raw + bad + b'\r\n'
            report = process(data, file, code=1)
            require(report == process(data, inline, code=1) and tools_since(start) == ['jsoncheck', 'jsoncheck'],
                    '坏记录仍触发了统计或两种检查不一致')
            require(report['records'] == 5 and report['valid'] == 4 and report['invalid'] == 1
                    and report['samples'][0]['record_line'] == 5 and report['samples'][0]['pointer'] == pointer,
                    '坏记录计数或定位错误')
            if pointer is None:
                require(report[problem] == 1, '重复键和语法错误未区分')
            else:
                field = next(p for p in report['pointers'] if p['pointer'] == pointer)
                require(field['missing'] == int(problem == 'missing')
                        and field['type_mismatches'] == int(problem != 'missing')
                        and (problem == 'missing' or field['types'][problem] == 1), '字段缺失和类型不符未区分')
        start = len(self.steps)
        require(process(raw, ('--rules', 'bad-rules.json'), code=3) is None
                and tools_since(start) == ['jsoncheck'], '非法规则仍触发了统计')

        self.phase = '记录数与字段值阻断'
        start = len(self.steps)
        empty = process(b'', requests, code=1)
        require(empty['min_records_met'] is False and empty['records'] == empty['invalid'] == 0
                and not empty['samples'] and tools_since(start) == ['jsoncheck'], '空批次触发统计或虚构了坏行')
        for bad, pointer, counter in [
            (b'{"service":"api","status":503,"msg":""}', '/msg', 'empty_strings'),
            (b'{"service":"hidden-service","status":503,"msg":"hidden-msg"}', '/service', 'enum_mismatches'),
        ]:
            start = len(self.steps)
            report = process(raw + bad, requests, code=1)
            field = next(p for p in report['pointers'] if p['pointer'] == pointer)
            require(report['min_records_met'] is True and report['valid'] == 4 and report['invalid'] == 1
                    and field[counter] == 1 and tools_since(start) == ['jsoncheck'], '字段值不合格时未正确阻断')

        self.phase = '日志解析阻断'
        for extra in (b'"time":"hidden-time"', b'"time":"2026-02-30T00:00:00Z"', b'"time":42', b'"level":false'):
            start = len(self.steps)
            bad = b'{"msg":"hidden-msg","service":"api","status":503,' + extra + b'}'
            report = process(raw + bad, requests, log_code=3)
            require(report['records'] == report['valid'] == 5 and tools_since(start) == ['jsoncheck', 'logx'],
                    '可选字段异常后仍继续统计')

        self.phase = '质量检查后统计'
        start = len(self.steps)
        basic = self.machine('jsoncheck', *check, *inline, '-', data=raw, hidden=hidden)
        require(basic == self.machine('jsoncheck', *check, *file, '-', data=raw, hidden=hidden)
                and basic['records'] == basic['valid'] == 4, '两种基础规则检查结果不符')
        report = process(raw, requests)
        require(report['min_records_met'] is True and report['records'] == report['valid'] == 4
                and tools_since(start) == ['jsoncheck'] * 3 + ['logx'] * 3, '请求规则与统计调用顺序不符')

    def inventory(self):
        payload = b'candidate\n'
        for index, name in enumerate(('old.bin', 'first copy.bin', 'second.bin')):
            self.write(name, payload if index else b'old')
            timestamp = 1700000000 + index * 60
            os.utime(self.cwd / name, (timestamp, timestamp))
        flags = ('--type', 'file', '--top', '2', '-0')
        self.upstream_failure('recentx', *flags, 'missing', code=4)
        raw = self.invoke('recentx', *flags, '.')
        expected = ['second.bin', 'first copy.bin']
        require(raw == b'second.bin\0first copy.bin\0', '修改时间排序或 NUL 清单错误')
        sizes = self.machine('sizex', '--read0', '-', data=raw)['paths']
        require([row['path'] for row in sizes] == expected and
                all(row['bytes'] == len(payload) and not row['errors'] for row in sizes), '清单大小统计错误')
        files = self.machine('hashx', 'hash', '--files0-from', '-', data=raw)['files']
        require([row['path'] for row in files] == expected and
                all(row['ok'] and row['hash'] == hashlib.sha256(payload).hexdigest() for row in files),
                '清单中候选内容不一致')

    def listener(self):
        with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
            try:
                if os.name == 'nt':
                    listener.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
                listener.bind(('127.0.0.1', 0))
            except OSError as error:
                raise Blocked('无法绑定私有回环端口') from error
            port = str(listener.getsockname()[1])
            target = '127.0.0.1:' + port
            closed = self.upstream_failure('portcheck', target, machine=True, code=1)
            require(not closed['reachable'], '尚未监听的端口不应连通')
            listener.listen()
            probe = self.machine('portcheck', target)
            require(probe['reachable'] and str(probe['port']) == port, '练习端口没有连通')
            owners = self.machine('ownx', '--diagnostics', 'port', port)
            owner = next(row for row in owners['listeners'] if row['pid'] == os.getpid())
            ps = self.machine('pidofx', '--parent', '--diagnostics', owner['name'])
            process = next(row for row in ps['processes'] if row['pid'] == owner['pid'])
            require(process['ppid_status'] == 'available' and process['ppid'] == os.getppid(), '未确认练习父进程')
            args = ('--pid', str(process['pid']), '--ancestors')
            tree = self.invoke('proctree', *args)
            require(str(process['pid']).encode() in tree and str(process['ppid']).encode() in tree,
                    '祖先文本树未包含目标及父进程')
            forest = self.machine('proctree', *args, '--minimal')
            stack = list(forest['roots'])
            while stack:
                node = stack.pop()
                require(set(node) == {'pid', 'ppid', 'name', 'children'}, '精简进程树含额外字段')
                if node['pid'] == process['ppid'] and any(c['pid'] == process['pid'] for c in node['children']):
                    return
                stack.extend(node['children'])
            raise Failure('未在精简进程树中找到对应父子关系')

    def config(self):
        self.env['XR_CONFIG'] = 'one'
        self.write('template.env', 'XR_CONFIG=\n')
        self.write('target.env', 'XR_CONFIG=one\n')
        self.write('vars.txt', 'XR_CONFIG\n')
        self.write('bad.json', '{"required":["XR_CONFIG"],"types":{"XR_CONFIG":"integer"}}')
        failure = self.upstream_failure('kvx', 'check', '--rules', 'bad.json', 'target.env', code=1,
                                        machine=True, hidden=(b'"one"',))
        require(failure['type_mismatches'] == [dict(key='XR_CONFIG', expected_type='integer')], '错误类型未被拒绝')
        self.write('rules.json', '{"required":["XR_CONFIG"],"types":{"XR_CONFIG":"string"},"non_empty":true}')
        for flags in [('--template', 'template.env', '--non-empty'), ('--rules', 'rules.json')]:
            report = self.machine('kvx', 'check', *flags, 'target.env', hidden=(b'"one"',))
            require(report['valid'], '配置文件未通过检查')
        self.machine('envx', '--check', '--non-empty', 'XR_CONFIG', hidden=(b'"one"',))
        self.invoke('driftx', 'snapshot', '--scope', 'env', '--env-state-only', '--vars-file', 'vars.txt', 'state.json')
        require(b'"one"' not in (self.cwd / 'state.json').read_bytes(), '快照泄露变量原值')
        self.env['XR_CONFIG'] = 'two'
        args = ('check', '--use-snapshot-scope', '--json', 'state.json')
        require(json.loads(self.invoke('driftx', *args))['ok'], '非空值替换不应改变状态')
        self.phase = '下游负例'
        del self.env['XR_CONFIG']
        self.machine('envx', '--check', '--non-empty', 'XR_CONFIG', code=1)
        delta = self.invoke('driftx', *args, code=1)
        require(b'XR_CONFIG' in delta and b'"one"' not in delta and b'"two"' not in delta, '缺失状态报告错误')


GROUPS = {'D01': Chain.source_files, 'D02': Chain.build, 'D03': Chain.record,
          'D04': Chain.inventory, 'D05': Chain.listener, 'D06': Chain.config}


def run(folder, name):
    steps = []
    row = dict(status='failed', steps=steps)
    try:
        with tempfile.TemporaryDirectory(prefix='xutils-chains-') as tmp:
            GROUPS[name](Chain(folder, Path(tmp), steps))
        row['status'] = 'passed'
    except Failure as error:
        row['reason'] = str(error)
    except Blocked as error:
        row.update(status='blocked', reason=str(error))
    except subprocess.TimeoutExpired:
        row['reason'] = '单步命令超过 20 秒'
    except OSError as error:
        row['reason'] = f'启动或文件操作失败，系统错误 {error.errno}'
    except (ValueError, KeyError, TypeError, IndexError, StopIteration):
        row['reason'] = '未找到预期记录或结果格式错误'
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--bin', type=Path, required=True, help='可信程序目录')
    parser.add_argument('--group', action='append', choices=GROUPS, help='选择组号，允许重复指定')
    parser.add_argument('--output', type=Path, help='新建 UTF-8 JSON 摘要')
    args = parser.parse_args()
    folder = args.bin.resolve()
    if not folder.is_dir():
        parser.error('程序目录不存在')
    try:
        stream = args.output.open('x', encoding='utf-8') if args.output else None
    except OSError:
        parser.error('无法新建摘要文件，请检查目录和文件名')
    try:
        reports = {}
        for name in dict.fromkeys(args.group or GROUPS):
            row = reports[name] = run(folder, name)
            print(name, {'passed': '通过', 'blocked': '阻塞', 'failed': '失败'}[row['status']], row.get('reason', ''))
        counts = {s: sum(row['status'] == s for row in reports.values()) for s in ('passed', 'blocked', 'failed')}
        if stream:
            json.dump(dict(**counts, groups=reports), stream, indent=2, ensure_ascii=False)
            stream.write('\n')
        return int(counts['passed'] != len(reports))
    finally:
        if stream:
            stream.close()


if __name__ == '__main__':
    raise SystemExit(main())
