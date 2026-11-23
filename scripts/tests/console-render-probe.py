"""第一阶段 Windows 真控制台字符复现。只设置私有隐藏控制台，不改用户终端。
默认诊断模式的 reproduced 表示观察到缺陷；--acceptance 要求所有显示与路由通过。仅执行指定工具的只读命令。
"""
import argparse
import ctypes as c
from ctypes import wintypes as w
import hashlib
import json
import os
from pathlib import Path
import subprocess
import shutil
import sys

class Coord(c.Structure):
    _fields_ = [('x', c.c_short), ('y', c.c_short)]
class Rect(c.Structure):
    _fields_ = [('left', c.c_short), ('top', c.c_short), ('right', c.c_short), ('bottom', c.c_short)]
class Character(c.Union):
    _fields_ = [('unicode', w.WCHAR), ('ascii', c.c_char)]
class Cell(c.Structure):
    _fields_ = [('char', Character), ('attributes', w.WORD)]
class Info(c.Structure):
    _fields_ = [('size', Coord), ('cursor', Coord), ('attr', w.WORD), ('window', Rect), ('maximum', Coord)]

def digest(path):
    return hashlib.sha256(Path(path).read_bytes()).hexdigest()

def worker(request_file):
    import msvcrt
    request = json.loads(Path(request_file).read_text(encoding='utf-8-sig'))
    report = Path(request['report'])
    k = c.WinDLL('kernel32', use_last_error=True)
    k.CreateFileW.argtypes = [w.LPCWSTR,w.DWORD,w.DWORD,c.c_void_p,w.DWORD,w.DWORD,w.HANDLE]
    k.CreateFileW.restype = w.HANDLE
    k.GetConsoleScreenBufferInfo.argtypes = [w.HANDLE,c.POINTER(Info)]
    k.SetConsoleScreenBufferSize.argtypes = [w.HANDLE,Coord]
    k.SetConsoleCursorPosition.argtypes = [w.HANDLE,Coord]
    k.ReadConsoleOutputW.argtypes = [w.HANDLE,c.POINTER(Cell),Coord,Coord,c.POINTER(Rect)]
    k.WriteConsoleW.argtypes = [w.HANDLE,w.LPCWSTR,w.DWORD,c.POINTER(w.DWORD),c.c_void_p]
    k.WriteFile.argtypes = [w.HANDLE,c.c_void_p,w.DWORD,c.POINTER(w.DWORD),c.c_void_p]
    k.GetConsoleMode.argtypes = [w.HANDLE,c.POINTER(w.DWORD)]
    k.SetConsoleMode.argtypes = [w.HANDLE,w.DWORD]
    k.FillConsoleOutputCharacterW.argtypes = [w.HANDLE,w.WCHAR,w.DWORD,Coord,c.POINTER(w.DWORD)]
    k.GetConsoleOutputCP.restype = w.UINT
    def check(ok):
        if not ok: raise c.WinError(c.get_last_error())
    handle = k.CreateFileW('CONOUT$',0xC0000000,3,None,3,0,None)
    if handle == c.c_void_p(-1).value: raise c.WinError(c.get_last_error())
    fd = msvcrt.open_osfhandle(handle, os.O_RDWR | os.O_BINARY)
    os.set_inheritable(fd, True)
    inp = os.open('CONIN$',os.O_RDONLY | os.O_BINARY)
    os.set_inheritable(inp, True)
    try:
        info=Info(); check(k.GetConsoleScreenBufferInfo(handle,c.byref(info)))
        width=max(180,info.size.x); height=max(1200,info.size.y)
        check(k.SetConsoleScreenBufferSize(handle,Coord(width,height)))
        check(k.SetConsoleCP(request['cp']));check(k.SetConsoleOutputCP(request['cp']))
        mode=w.DWORD();check(k.GetConsoleMode(handle,c.byref(mode)))
        check(k.SetConsoleMode(handle,mode.value | 4))
        def clear():
            count=w.DWORD()
            check(k.FillConsoleOutputCharacterW(handle,' ',width*height,Coord(0,0),c.byref(count)))
            check(k.SetConsoleCursorPosition(handle,Coord(0,0)))
        def read():
            check(k.GetConsoleScreenBufferInfo(handle,c.byref(info)))
            if info.cursor.y >= height-2: raise RuntimeError('屏幕缓冲区不足，不能把截断当乱码')
            rows=info.cursor.y+1
            cells=(Cell*(width*rows))();region=Rect(0,0,width-1,rows-1)
            check(k.ReadConsoleOutputW(handle,cells,Coord(width,rows),Coord(0,0),c.byref(region)))
            # 逐物理单元读取，跳过全角字符的尾单元；不可按UTF-16字符数重切终端列宽。
            lines=[]
            for y in range(rows):
                lines.append(''.join(cell.char.unicode for cell in cells[y*width:(y+1)*width]
                    if not cell.attributes & 0x0200).rstrip())
            return '\n'.join(lines).strip().encode('utf-16-le','surrogatepass').decode('utf-16-le')
        # 正控制使用 Unicode API，负控制故意以另一代码页发送字节。
        clear(); sentinel='中文显示控制'; written=w.DWORD()
        check(k.WriteConsoleW(handle,sentinel,len(sentinel),c.byref(written),None))
        positive=read();clear()
        # 单独保存非 BMP Unicode 正控制，辨别屏幕读取 API 是否能还原补充平面。
        nonbmp='😀边界';check(k.WriteConsoleW(handle,nonbmp,4,c.byref(written),None))
        nonbmp_positive=read();clear()
        check(k.SetConsoleOutputCP(936))
        data=sentinel.encode('utf-8');check(k.WriteFile(handle,data,len(data),c.byref(written),None))
        negative=read();clear();check(k.SetConsoleOutputCP(request['cp']))
        reference=request.get('reference_text')
        reference_rendered=None
        if reference is not None:
            # 对超长非 BMP 场景先直接写同一 Unicode 文本；不使用产品输出构造期望。
            clear();check(k.WriteConsoleW(handle,reference,len(reference.encode('utf-16-le'))//2,c.byref(written),None))
            reference_rendered=read();clear()
        cmd=request['command']
        before=[k.GetConsoleCP(), k.GetConsoleOutputCP()]
        redirects=request.get('redirects', 'console')
        files={}
        handles={}
        for channel in ['stdout','stderr']:
            if redirects in ['files', channel+'-file']:
                path=report.with_name(report.stem+'-'+channel+'.bin')
                handles[channel]=path.open('wb')
                files[channel]=path
        with subprocess.Popen(cmd,stdin=inp,stdout=handles.get('stdout',fd),stderr=handles.get('stderr',fd),env={**os.environ,'NO_COLOR':'1'}) as child:
            try: code=child.wait(timeout=20)
            except subprocess.TimeoutExpired:
                child.kill();child.wait();raise
        for stream in handles.values(): stream.close()
        rendered=read();after=[k.GetConsoleCP(), k.GetConsoleOutputCP()]
        channel=request.get('channel','stdout')
        file_data={name:path.read_bytes() for name,path in files.items()}
        file_text={name:data.decode('utf-8') for name,data in file_data.items()}
        expected_text=file_text[channel] if channel in files else rendered
        routes_ok=all(not text for name,text in file_text.items() if name != channel)
        if channel in files: routes_ok=routes_ok and not rendered
        bytes_ok=all(not data.startswith(b'\xef\xbb\xbf') for data in file_data.values())
        has_expected=request['expected'] in expected_text
        reference_ok=True
        if reference is not None:
            if channel in files:
                reference_ok=file_text[channel]==reference
            else:
                reference_ok=rendered==reference_rendered and '边界' in rendered
                has_expected=reference_ok
        
        report.write_text(json.dumps({'command':cmd,'exit_code':code,'cp_before':before,'cp_after':after,
          'console_mode':mode.value|4,'nonbmp_positive':nonbmp_positive,'positive':positive,'negative':negative,'rendered':rendered,
          'has_expected':has_expected,'expected':request['expected'],'reference_ok':reference_ok,
          'reference_rendered':reference_rendered,
          'redirects':redirects,'files':{name:str(path) for name,path in files.items()},
          'file_text':file_text,'routes_ok':routes_ok,'bytes_ok':bytes_ok,
          'controls_ok':positive==sentinel and negative!=sentinel},ensure_ascii=False,indent=2),encoding='utf-8')
    finally:
        os.close(inp);os.close(fd)

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--worker')
    p.add_argument('--executable',action='append')
    p.add_argument('--pwsh')
    p.add_argument('--out')
    p.add_argument('--acceptance',action='store_true',help='产品门禁：显示错误、路由错误或代码页改变均返回非零')
    args=p.parse_args()
    if os.name!='nt':p.error('此复现器需要 Windows 控制台 API')
    if args.worker:return worker(args.worker)
    if not args.executable or not args.pwsh or not args.out:p.error('需要 --executable、--pwsh 和 --out')
    parent_k=c.WinDLL('kernel32');parent_before=[parent_k.GetConsoleCP(),parent_k.GetConsoleOutputCP()]
    out=Path(args.out).resolve();out.mkdir(parents=True,exist_ok=False)
    records=[];artifacts=[]
    cases=[(['-h'],'路径',0),(['normalize','中文目录/子目录'],'中文目录/子目录',0),(['--未知选项'],'未知选项',2)]
    if args.acceptance: cases.append((['normalize','a'*16383+'😀边界'+'z'*4000],'😀边界',0))
    for index,exe in enumerate(args.executable):
        exe=str(Path(exe).resolve());initial_hash=digest(exe)
        source_exe=exe
        if args.acceptance:
            copy=out/f'中文产物路径-{index}'/'pathx.exe';copy.parent.mkdir()
            shutil.copy2(exe,copy);exe=str(copy)
            if digest(exe)!=initial_hash:raise RuntimeError('中文路径复制产物哈希不一致')
        ver=subprocess.run([exe,'--version'],capture_output=True,timeout=10)
        artifacts.append({'path':exe,'source_path':source_exe,'sha256':initial_hash,'version':ver.stdout.decode('utf-8','replace').strip()})
        for ci,(argv,expected,exit_code) in enumerate(cases):
            pipe=subprocess.run([exe,*argv],capture_output=True,timeout=20,env={**os.environ,'NO_COLOR':'1'})
            data=pipe.stdout+pipe.stderr
            (out/f'{index}-{ci}-stdout.bin').write_bytes(pipe.stdout)
            (out/f'{index}-{ci}-stderr.bin').write_bytes(pipe.stderr)
            decoded=data.decode('utf-8')
            records.append({'artifact':index,'case':ci,'mode':'pipe','has_expected':expected in decoded,'exit_code':pipe.returncode,'expected_exit':exit_code,'bytes_ok':not pipe.stdout.startswith(b'\xef\xbb\xbf') and not pipe.stderr.startswith(b'\xef\xbb\xbf'),'routes_ok':not (pipe.stdout if exit_code else pipe.stderr)})
            for cp in [936,65001]:
                for shell in ['native','pwsh']:
                    for redirects in (['console','stdout-file','stderr-file','files'] if args.acceptance else ['console']):
                        name=f'{index}-{ci}-{cp}-{shell}-{redirects}'
                        if shell=='native':cmd=[exe,*argv]
                        else:
                            quote=lambda s:"'"+s.replace("'","''")+"'"
                            expr='& '+ ' '.join(quote(s) for s in [exe,*argv])+'; exit $LASTEXITCODE'
                            cmd=[args.pwsh,'-NoLogo','-NoProfile','-NonInteractive','-Command',expr]
                        request=out/f'{name}-request.json';result=out/f'{name}.json'
                        request.write_text(json.dumps({'command':cmd,'cp':cp,'expected':expected,'report':str(result),'channel':'stderr' if exit_code else 'stdout','redirects':redirects,'reference_text':(argv[1]+'\r\n') if ci==3 else None},ensure_ascii=False),encoding='utf-8')
                        si=subprocess.STARTUPINFO();si.dwFlags|=subprocess.STARTF_USESHOWWINDOW;si.wShowWindow=0
                        child=subprocess.run([sys.executable,str(Path(__file__).resolve()),'--worker',str(request)],
                            creationflags=subprocess.CREATE_NEW_CONSOLE,startupinfo=si,capture_output=True,timeout=35)
                        if child.returncode or not result.exists():
                            raise RuntimeError(f'{name}: '+child.stderr.decode('utf-8','replace'))
                        row=json.loads(result.read_text(encoding='utf-8'))
                        row.update(artifact=index,case=ci,mode=shell,expected_exit=exit_code)
                        records.append(row)
        if digest(exe)!=initial_hash:raise RuntimeError('被测产物发生变化')
    result={'artifacts':artifacts,'pwsh':args.pwsh,'records':records,
      'scope':'隐藏经典 Windows 控制台字符缓冲区；中文严格比对；非BMP长文本与独立WriteConsoleW正控制比对（ReadConsoleOutputW可返回替代字符），不证明glyph/排版、所有终端模拟器或用户profile',
      'controls_ok':all(r.get('controls_ok',True) for r in records),
      'exit_codes_ok':all(r['exit_code']==r['expected_exit'] for r in records)}
    result['parent_before']=parent_before
    result['parent_after']=[parent_k.GetConsoleCP(),parent_k.GetConsoleOutputCP()]
    result['settings_ok']=parent_before==result['parent_after'] and all(r.get('cp_before')==r.get('cp_after') for r in records if r['mode']!='pipe')
    result['bytes_ok']=all(r.get('bytes_ok',True) and r.get('reference_ok',True) for r in records)
    result['routes_ok']=all(r.get('routes_ok',True) for r in records)
    result['reproduced']=any(not r['has_expected'] for r in records if r['mode']!='pipe')
    (out/'summary.json').write_text(json.dumps(result,ensure_ascii=False,indent=2),encoding='utf-8')
    print(json.dumps({'artifacts':artifacts,'cases':len(records),'controls_ok':result['controls_ok'],
      'exit_codes_ok':result['exit_codes_ok'],'reproduced':result['reproduced'],
      'unexpected_text':[{k:r.get(k) for k in ['artifact','case','mode','cp_before','cp_after']} for r in records if not r['has_expected']]},ensure_ascii=False,indent=2))
    passed=result['controls_ok'] and result['exit_codes_ok'] and result['settings_ok'] and result['bytes_ok'] and result['routes_ok']
    if args.acceptance: passed=passed and all(r['has_expected'] for r in records)
    return 0 if passed else 1

if __name__=='__main__':
    sys.exit(main())
