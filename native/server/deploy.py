"""Install additive native authorization routes on both portals. Code-only rollback."""
import argparse
import ast
import fcntl
import hashlib
import importlib.util
import json
import os
import pwd
import shutil
import subprocess
import tempfile
import time
import urllib.request
import urllib.error
from pathlib import Path

ROOT=Path(__file__).resolve().parent
SITES=(('best',Path('/opt/best-portal'),'best-portal'),('store',Path('/opt/store-portal'),'store-portal'))
CONTROL=Path('/root/rooney-residential-activation/scripts/residential-control.py')

def command(args,**kwargs):return subprocess.run(args,check=True,capture_output=True,text=True,**kwargs).stdout.strip()

def residential():
    if not CONTROL.is_file():raise RuntimeError('找不到现有家宽状态工具，未修改服务。')
    raw=json.loads(command(['/usr/bin/python3','-B',str(CONTROL),'status'],timeout=100))
    return {k:raw.get(k) for k in ('registered','rule_index','paused','sales_enabled')}

def patched(source):
    if 'import rooney_native' in source:
        if "rooney_native.handle_get(self, path)" not in source or "rooney_native.handle_post(self, path)" not in source:raise RuntimeError('已有不完整原生授权补丁，未覆盖。')
        return source
    anchor='class Handler(base.Handler):'
    if source.count(anchor)!=1:raise RuntimeError('Handler 版本不匹配。')
    source=source.replace(anchor,'import rooney_native\n\n'+anchor,1)
    for method in ('GET','POST'):
        anchor=f'    def do_{method}(self):\n        path = urlsplit(self.path).path\n'
        if source.count(anchor)!=1:raise RuntimeError('接口版本不匹配，未修改。')
        source=source.replace(anchor,anchor+f'        if rooney_native.handle_{method.lower()}(self, path):\n            return\n',1)
    ast.parse(source)
    return source

def put(path,data,mode):
    temp=path.with_name(path.name+'.native-new');temp.write_bytes(data);temp.chmod(mode);os.replace(temp,path)

def main():
    ap=argparse.ArgumentParser();ap.add_argument('--check',action='store_true');ap.add_argument('--execute',action='store_true');args=ap.parse_args()
    if args.check==args.execute:ap.error('请选择 --check 或 --execute')
    command(['/usr/bin/python3','-B',str(ROOT/'test_native_auth.py')],timeout=30)
    before=residential();prepared=[];users=set();protected={}
    for site,app,service in SITES:
        path=app/'app.py';old=path.read_bytes();new=patched(old.decode()).encode()
        prepared.append((site,app,service,path,old,new))
        user=command(['systemctl','show',service,'-p','User','--value']) or 'root';users.add(user)
        for name in ('residential.py','fleet.py','fulfillment.py'):
            p=app/name
            if not p.is_file():raise RuntimeError('找不到业务文件，停止。')
            protected[str(p)]=hashlib.sha256(p.read_bytes()).hexdigest()
        if command(['systemctl','is-active',service])!='active':raise RuntimeError('网站服务当前未运行，停止。')
    if len(users)!=1:raise RuntimeError('两个网站运行用户不同，需要先确定共享授权目录权限；未修改。')
    account=pwd.getpwnam(users.pop())
    print('PASS：隔离登录、一次性授权、PKCE、跨站及现有业务文件检查通过')
    if args.check:return
    lock=Path('/run/rooney-native-auth-deploy.lock').open('a')
    try:fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
    except BlockingIOError:raise RuntimeError('另一个原生授权部署正在运行，请稍后重试。')
    backup=Path('/var/backups/best-portal')/('native-auth-'+str(time.time_ns()));backup.mkdir(mode=0o700,parents=True)
    state=Path('/var/lib/rooney-native-auth');state.mkdir(mode=0o700,exist_ok=True);os.chown(state,account.pw_uid,account.pw_gid)
    originals=[]
    try:
        for site,app,service,path,old,new in prepared:
            target=backup/site;target.mkdir(mode=0o700)
            for p,data in ((path,new),(app/'rooney_native.py',(ROOT/'rooney_native.py').read_bytes())):
                saved=p.read_bytes() if p.exists() else None;originals.append((p,saved,p.stat().st_mode&0o777 if p.exists() else 0o644))
                if saved is not None:(target/p.name).write_bytes(saved)
                put(p,data,originals[-1][2])
            dropin=Path('/etc/systemd/system')/(service+'.service.d')/'60-native-auth.conf';dropin.parent.mkdir(parents=True,exist_ok=True)
            saved=dropin.read_bytes() if dropin.exists() else None;originals.append((dropin,saved,0o644))
            if saved is not None:(target/'60-native-auth.conf').write_bytes(saved)
            put(dropin,b'[Service]\nReadWritePaths=/var/lib/rooney-native-auth\n',0o644)
        command(['systemctl','daemon-reload'])
        for _,_,service,_,_,_ in prepared:command(['systemctl','restart',service],timeout=90)
        for site,_,service,_,_,_ in prepared:
            if command(['systemctl','is-active',service])!='active':raise RuntimeError('网站服务启动失败。')
            port=8769 if site=='best' else 8770
            ready=False
            for _ in range(20):
                try:
                    opener=urllib.request.build_opener(urllib.request.ProxyHandler({}))
                    opener.open(f'http://127.0.0.1:{port}/client/authorize?request=invalid',timeout=2)
                except urllib.error.HTTPError as e:
                    if e.code==400 and json.loads(e.read()).get('error')=='授权编号无效。':ready=True;break
                except (OSError,ValueError):pass
                time.sleep(.5)
            if not ready:raise RuntimeError('原生授权接口就绪检查失败。')
        for name,sha in protected.items():
            if hashlib.sha256(Path(name).read_bytes()).hexdigest()!=sha:raise RuntimeError('业务文件发生变化。')
        if residential()!=before:raise RuntimeError('家宽销售状态与部署前不一致。')
    except Exception:
        for path,saved,mode in reversed(originals):
            if saved is None:path.unlink(missing_ok=True)
            else:put(path,saved,mode)
        command(['systemctl','daemon-reload'])
        for _,_,service,_,_,_ in prepared:command(['systemctl','restart',service],timeout=90)
        raise
    print('PASS：双站原生登录授权接口已安装，家宽状态保持原样。备份：',backup)

if __name__=='__main__':
    try:main()
    except Exception as exc:
        print('部署未完成：',type(exc).__name__,str(exc)[:240]);raise SystemExit(1)
