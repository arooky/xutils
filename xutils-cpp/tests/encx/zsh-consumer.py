"""在私有PTY中让Zsh实际按TAB，不执行待补全命令。"""
import argparse
import os
import pathlib
import pty
import re
import select
import shlex
import signal
import subprocess
import tempfile
import time


parser=argparse.ArgumentParser()
parser.add_argument('--zsh',required=True)
parser.add_argument('--prefix',default='')
parser.add_argument('--completion',required=True)
args=parser.parse_args()
assert not pathlib.Path(args.completion+'.pty.log').exists(), '拒绝覆盖终端证据'
ansi=re.compile(rb'\x1b\[[0-?]*[ -/]*[@-~]')

with tempfile.TemporaryDirectory(prefix='encx-zsh-consumer-') as temporary:
    root=pathlib.Path(temporary)
    for name in ['normal.txt','completion-file.txt','space name.txt','--path.txt']:(root/name).write_text('fixture',encoding='utf-8')
    lines=[]
    if args.prefix:
        prefix=pathlib.Path(args.prefix)
        modules=list((prefix/'usr/lib').glob('*/zsh/*'))
        assert modules, '私有Zsh模块缺失'
        directories=[p for p in (prefix/'usr/share/zsh/functions').rglob('*') if p.is_dir()]
        lines+=['module_path=('+ ' '.join(shlex.quote(str(p)) for p in modules)+' $module_path)',
                'fpath=('+ ' '.join(shlex.quote(str(p)) for p in directories)+' $fpath)']
    lines+=['autoload -Uz compinit','compinit -D -i',
            'source '+shlex.quote(args.completion),"PROMPT='ENCX_READY> '","RPROMPT=''",'unsetopt BEEP', 'bindkey -e', 'KEYTIMEOUT=1', 'cd '+shlex.quote(str(root)), 'encx_capture() { zle -I; print -r -- "__BUFFER__${BUFFER}__END__"; zle redisplay; }', 'zle -N encx_capture', "bindkey '^X' encx_capture"]
    (root/'.zshrc').write_text('\n'.join(lines)+'\n',encoding='utf-8')
    master,slave=pty.openpty()
    env=dict(os.environ,ZDOTDIR=str(root),TERM='xterm')
    process=subprocess.Popen([args.zsh,'-d','-i'],stdin=slave,stdout=slave,stderr=slave,env=env,start_new_session=True)
    os.close(slave)
    transcript=bytearray()

    def collect(seconds):
        data=bytearray()
        until=time.monotonic()+seconds
        while time.monotonic()<until:
            ready,_,_=select.select([master],[],[],min(.1,max(0,until-time.monotonic())))
            if ready:
                chunk=os.read(master,65536)
                if not chunk: break
                data+=chunk
        transcript.extend(data)
        return ansi.sub(b'',bytes(data)).decode('utf-8','replace')

    try:
        initial=''
        for _ in range(50):
            initial+=collect(.1)
            if 'ENCX_READY> ' in initial: break
        assert 'ENCX_READY> ' in initial, initial
        cases=[('encx --files0-f','encx --files0-from'),('encx --files0-from norm','encx --files0-from normal.txt'),('encx norm','encx normal.txt'),('encx --expect-newline non','encx --expect-newline none'),('encx completion zs','encx completion zsh'),('encx -- --pa','encx -- --path.txt'),('encx inspect -- --pa','encx inspect -- --path.txt'),('encx normal.txt --expect-n','encx normal.txt --expect-newline'),('encx --exclude convert norm','encx --exclude convert normal.txt'),('encx sp',r'encx space\ name.txt')]
        for query,expected in cases:
            os.write(master,query.encode()+b'\t')
            collect(.4)
            os.write(master,b'\x18')
            rendered=collect(.2)
            matches=re.findall(r'__BUFFER__(.*?)__END__',rendered)
            assert matches and matches[-1].strip()==expected,(query,expected,rendered)
            print('PASS '+query+' -> '+matches[-1].strip())
            os.write(master,b'\x15')
            collect(.1)
        os.write(master,b'\x15\x04')
        process.wait(timeout=3)
        assert process.returncode==0, process.returncode
        print('Zsh真实TAB消费通过：默认路径、选项值、shell值、--边界及带空格路径；未按Enter执行目标')
    finally:
        with pathlib.Path(args.completion+'.pty.log').open('xb') as log:
            log.write(transcript)
        if process.poll() is None:
            os.killpg(process.pid,signal.SIGKILL)
            process.wait()
        os.close(master)
