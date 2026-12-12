"""平台单独发布，覆盖错包、漏包、草稿身份及标签绑定。"""
import os
from pathlib import Path
import runpy
import unittest
from unittest.mock import Mock, patch

script = runpy.run_path(str(Path(__file__).parents[1]/'publish-packages.py'))
publish = script['publish']
plan = script['plan']
validate = script['validate']


class PackageRelease(unittest.TestCase):
    def setUp(self):
        self.tag = 'win-x64-20261212'
        self.sha = 'a'*40
        self.rows = {'whichx': ('0.7.3', 'b'*64, self.tag),
                     'pathx': ('0.8.5', 'c'*64, 'win-x64-20261112')}
        with patch.dict(script['INDEX'], read_index=lambda *_: self.rows):
            _, self.hashes, self.sums = plan(self.tag)
        self.draft = dict(tag_name=self.tag, target_commitish=self.sha, draft=True, prerelease=False,
                          assets=[dict(name=n, state='uploaded', digest='sha256:'+h)
                                  for n, h in self.hashes.items()])

    def test_select_only_requested_tag(self):
        self.assertEqual(set(self.hashes), {'whichx-0.7.3-win-x64.zip', 'install.ps1',
                                            'win-x64.tsv', 'SHA256SUMS'})
        self.assertIn(b'  whichx-0.7.3-win-x64.zip\n', self.sums)
        for bad in ('win-x64-30001224', 'whichx-v0.7.3', 'win-x64-../test', 'linux-x64-wrong'):
            with self.assertRaises(ValueError):
                plan(bad)

    def test_one_creation_across_delayed_listing_and_resume(self):
        lookup = script['find_draft']
        create = Mock()
        listing = Mock(side_effect=[[], [], [], [self.draft], [self.draft]])
        with patch.dict(lookup.__globals__, api=listing), patch('time.sleep') as pause:
            self.assertIs(lookup(self.tag, create), self.draft)
            self.assertIs(lookup(self.tag, create), self.draft)
            create.assert_called_once_with()
            self.assertEqual(pause.call_count, 2)

    def test_missing_or_ambiguous_draft_cannot_publish(self):
        lookup = script['find_draft']
        for entries in ([], [self.draft, self.draft]):
            create = Mock()
            with patch.dict(lookup.__globals__, api=lambda _: entries), patch('time.sleep') as pause:
                with self.assertRaises(ValueError):
                    lookup(self.tag, create)
                self.assertEqual(create.call_count, 0 if entries else 1)
                self.assertEqual(pause.call_count, 0 if entries else 4)

    def test_draft_and_contents(self):
        def check(**kw):
            return validate(dict(self.draft, **kw), self.tag, self.sha, self.hashes)
        self.assertFalse(check())
        assets = self.draft['assets']
        for change in (dict(draft=False), dict(prerelease=True), dict(target_commitish='b'*40),
                       dict(tag_name='linux-x64-20261212'), dict(assets=assets[:-1]),
                       dict(assets=assets+assets[:1]), dict(assets=[dict(assets[0], digest='x'), *assets[1:]])):
            with self.assertRaises(ValueError):
                check(**change)
        incomplete = dict(self.draft, assets=assets[1:])
        self.assertEqual(validate(incomplete, self.tag, self.sha, self.hashes, partial=True),
                         {assets[0]['name']})

    def test_only_publish_bound_draft(self):
        annotations = dict(tag=self.tag, object=dict(type='commit', sha=self.sha),
                           message='Xutils-Packages: 52 '+self.hashes['SHA256SUMS'])
        calls = []

        def api(endpoint, *args):
            if endpoint.startswith('git/ref/'):
                return {'object': {'type': 'tag', 'sha': 'f'*40}}
            if endpoint.startswith('git/tags/'):
                return annotations
            self.assertEqual(endpoint, 'releases/52')
            if args:
                calls.append(args)
                return dict(self.draft, draft=False, html_url='https://example.invalid/test')
            return self.draft

        with patch.dict(os.environ, GITHUB_REPOSITORY='arooky/xutils', GITHUB_EVENT_NAME='push',
                        GITHUB_REF='refs/tags/'+self.tag, GITHUB_SHA=self.sha), \
             patch.dict(publish.__globals__, run=lambda *_: self.sha, check_ci=lambda _: None, api=api):
            publish(self.tag, self.hashes)
            annotations['message'] += 'extra'
            with self.assertRaises(ValueError):
                publish(self.tag, self.hashes)
        self.assertEqual(len(calls), 1)
        self.assertIn('draft=false', calls[0])


if __name__ == '__main__':
    unittest.main()
