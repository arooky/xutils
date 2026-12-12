"""离线模拟 gh 的二进制下载、附注标签及草稿状态变化。"""
import importlib.util
import json
from pathlib import Path
import subprocess
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('staged', Path(__file__).resolve().parents[1]/'staged-release.py')
staged = importlib.util.module_from_spec(spec)
spec.loader.exec_module(staged)
REPO = 'arooky/xutils'
BASE = 'repos/'+REPO
TAG = 'xutils-v2026.12.12'
SHA = 'a'*40
OBJECT = 'b'*40


class StagedTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.directory = Path(temp.name).resolve()/'portable'
        data = {name: b'\x00\xff'+name.encode() for name in staged.ZIPS}
        sums = ''.join(staged.p.sha(v)+'  '+k+'\n' for k, v in data.items()).encode()
        data['SHA256SUMS'] = sums
        self.payloads = dict(enumerate(data.values(), 1))
        self.assets = [dict(id=i, name=k, size=len(v), digest='sha256:'+staged.p.sha(v),
                            state='uploaded', url='https://invalid.example/') for i, (k, v) in enumerate(data.items(), 1)]
        self.release = dict(id=7, tag_name=TAG, target_commitish=SHA, draft=True, assets=self.assets)
        self.target = SHA
        self.writes = []
        self.args = ['--repo', REPO, '--tag', TAG, '--sha', SHA, '--draft', '7',
                     '--sha256', staged.p.sha(sums), '--portable', str(self.directory)]
        mock = patch.object(staged.subprocess, 'run', side_effect=self.gh)
        self.calls = mock.start()
        self.addCleanup(mock.stop)

    def gh(self, command, **kw):
        self.assertEqual(command[:4], ['gh', 'api', '--hostname', 'github.com'])
        path, options = command[4], command[5:]
        if path == BASE+'/releases/7':
            body = self.release
            if options:
                self.writes.append(options)
                body = dict(body, draft=False)
        elif path.startswith(BASE+'/releases/assets/'):
            self.assertEqual(options, ['-H', 'Accept: application/octet-stream'])
            kw['stdout'].write(self.payloads[int(path.split('/')[-1])])
            return subprocess.CompletedProcess(command, 0)
        elif path == BASE+'/git/ref/tags/'+TAG:
            body = dict(ref='refs/tags/'+TAG, object=dict(type='tag', sha=OBJECT))
        elif path == BASE+'/git/tags/'+OBJECT:
            body = dict(tag=TAG, sha=OBJECT, object=dict(type='commit', sha=self.target))
        else:
            self.fail('出现非预期 API 请求')
        return subprocess.CompletedProcess(command, 0, json.dumps(body).encode())

    def test_fetch_and_publish(self):
        staged.main(['fetch', *self.args])
        self.assertFalse(self.writes)
        for item in self.assets:
            self.assertEqual((self.directory/item['name']).read_bytes(), self.payloads[item['id']])
        with self.assertRaises(ValueError):
            staged.main(['fetch', *self.args])
        staged.main(['publish', *self.args])
        self.assertEqual(self.writes, [['--method', 'PATCH', '-F', 'draft=false', '-f', 'make_latest=true']])

    def test_reject_invalid_input_or_download(self):
        with self.assertRaises(ValueError):
            staged.main(['fetch', *self.args, '--repo', 'other/xutils'])
        self.calls.assert_not_called()
        with self.assertRaises(ValueError):
            staged.main(['fetch', *self.args, '--sha256', '0'*64])
        for number in self.payloads:
            with self.subTest(asset=number), patch.dict(self.payloads, {number: b'x'*len(self.payloads[number])}):
                with self.assertRaises(ValueError):
                    staged.main(['fetch', *self.args])
                self.assertFalse(self.directory.exists())
        self.assertFalse(self.writes)

    def test_recheck_before_patch(self):
        staged.main(['fetch', *self.args])
        for change in [dict(draft=False), dict(tag_name='other'), dict(target_commitish='master'),
                       dict(id=8), dict(assets=self.assets[:-1]), dict(assets=self.assets+self.assets[:1])]:
            with patch.dict(self.release, change), self.assertRaises(ValueError):
                staged.main(['publish', *self.args])
        for change in [dict(digest='sha256:'+'0'*64), dict(state='new'), dict(id=2), dict(name='../bad')]:
            with patch.dict(self.assets[0], change), self.assertRaises(ValueError):
                staged.main(['publish', *self.args])
        self.target = 'c'*40
        with self.assertRaises(ValueError):
            staged.main(['publish', *self.args])
        self.target = SHA
        (self.directory/staged.ZIPS[0]).write_bytes(b'x'*len(self.payloads[1]))
        with self.assertRaises(ValueError):
            staged.main(['publish', *self.args])
        self.assertFalse(self.writes)


if __name__ == '__main__':
    unittest.main()
