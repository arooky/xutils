"""Windows实际stdout断管后，stderr真实控制台的中文恢复诊断。"""
import argparse,hashlib,json,os,subprocess,sys
from pathlib import Path
if len(sys.argv)>1 and sys.argv[1]=='bridge':
 read,write=os.pipe();os.close(read)
 try:child=subprocess.Popen([sys.argv[2],sys.argv[3],sys.argv[4]],stdin=subprocess.DEVNULL,stdout=write)
 finally:os.close(write)
 raise SystemExit(child.wait(timeout=10))
p=argparse.ArgumentParser(description=__doc__);p.add_argument('executable',type=Path);p.add_argument('--out',type=Path,required=True);a=p.parse_args();exe=a.executable.resolve();root=a.out.resolve();root.mkdir(parents=True,exist_ok=False);first=root/'中文源😀.txt';second=root/'中文产物😀.txt';first.touch();second.touch();os.utime(first,(1577836830,1577836830));os.utime(second,(1577836800,1577836800));repo=Path(__file__).resolve().parents[3];screen=repo/'scripts/tests/console-render-probe.py';driver=Path(__file__).with_name('console_acceptance.py');rows=[]
control=subprocess.run([str(exe),str(first),str(second)],capture_output=True,timeout=10);assert control.returncode==0 and control.stdout and not control.stderr
startup=subprocess.STARTUPINFO();startup.dwFlags=subprocess.STARTF_USESHOWWINDOW;startup.wShowWindow=0
for cp in [936,65001]:
 report=root/f'{cp}.json';request=root/f'{cp}-request.json'
 request.write_text(json.dumps(dict(command=[sys.executable,str(Path(__file__).resolve()),'bridge',str(exe),str(first),str(second)],report=str(report),cp=cp,expected='输出失败',expected_all=['输出失败','检查管道或重定向'],channel='stderr',redirects='console')),encoding='utf-8')
 child=subprocess.run([sys.executable,str(driver),'--screen-worker',str(screen),'--output-worker',str(request)],creationflags=subprocess.CREATE_NEW_CONSOLE,startupinfo=startup,capture_output=True,timeout=20,cwd=root)
 row=json.loads(report.read_text(encoding='utf-8'));passed=child.returncode==0 and row['exit_code']==1 and all(row[key] for key in ['has_expected','all_expected','controls_ok','routes_ok','modes_preserved']) and row['cp_before']==row['cp_after'];rows.append(dict(cp=cp,passed=passed,evidence=str(report),worker_exit=child.returncode))
result=dict(executable=str(exe),sha256=hashlib.sha256(exe.read_bytes()).hexdigest(),completed=True,positive_exit=control.returncode,records=rows,passed=sum(r['passed'] for r in rows),failed=sum(not r['passed'] for r in rows));(root/'summary.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8');print(json.dumps(dict(passed=result['passed'],failed=result['failed'])));raise SystemExit(int(bool(result['failed'])))
