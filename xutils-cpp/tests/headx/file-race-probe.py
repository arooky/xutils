#!/usr/bin/env python3
"""仅Linux，自建普通文件/FIFO原子切换，保留修复前后原始结果。"""
import argparse, base64, hashlib, json, os, subprocess, tempfile, threading
from pathlib import Path

p=argparse.ArgumentParser(description=__doc__)
p.add_argument('--executable',type=Path,required=True)
p.add_argument('--out',type=Path,required=True)
p.add_argument('--require-safe',action='store_true')
p.add_argument('--attempts',type=int,default=80)
a=p.parse_args(); assert os.name=='posix'
exe=a.executable.resolve(); a.out.mkdir(parents=True,exist_ok=False)
records=[]
for flags in ([],['--hex','16'],['--entries']):
    with tempfile.TemporaryDirectory(prefix='headx-race-') as temporary:
        root=Path(temporary); body=b'abc\n'
        (root/'regular').write_bytes(body); os.mkfifo(root/'fifo')
        (root/'link').symlink_to('regular'); stop=threading.Event()
        def flip():
            try:
                while not stop.is_set():
                    for target in ('regular','fifo'):
                        (root/'candidate').symlink_to(target)
                        os.replace(root/'candidate',root/'link')
            finally: (root/'candidate').unlink(missing_ok=True)
        worker=threading.Thread(target=flip); worker.start()
        try:
            for attempt in range(a.attempts):
                process=subprocess.Popen([str(exe),*flags,'--json','link'],cwd=root,stdout=subprocess.PIPE,stderr=subprocess.PIPE)
                try:
                    out,err=process.communicate(timeout=.5)
                    data=json.loads(out)
                    assert process.returncode in (0,1,3,4) and data['ok']==(process.returncode==0)
                    records.append(dict(flags=flags,attempt=attempt,exit=process.returncode,stdout=base64.b64encode(out).decode(),stderr=base64.b64encode(err).decode()))
                except subprocess.TimeoutExpired:
                    process.kill(); out,err=process.communicate()
                    records.append(dict(flags=flags,attempt=attempt,status='blocked-on-open',stdout=base64.b64encode(out).decode(),stderr=base64.b64encode(err).decode()))
                    break
        finally: stop.set(); worker.join()
        assert (root/'regular').read_bytes()==body
summary=dict(executable=str(exe),artifact_sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),
    hangs=sum(r.get('status')=='blocked-on-open' for r in records),attempts=len(records),records=records)
(a.out/'result.json').write_text(json.dumps(summary,ensure_ascii=False,indent=2),encoding='utf8')
print(json.dumps({k:v for k,v in summary.items() if k!='records'},ensure_ascii=False))
assert summary['hangs']==0 if a.require_safe else summary['hangs']>0
