"""Install additive native authorization routes on both portals. Code-only rollback."""
import argparse
import ast
from contextlib import closing
import fcntl
import grp
import hashlib
import json
import os
import secrets
import shutil
import sqlite3
import subprocess
import tempfile
import time
import urllib.request
import urllib.error
from pathlib import Path
from auth_permissions import GROUP, STATE, Permissions

ROOT=Path(__file__).resolve().parent
SITES=(('best',Path('/opt/best-portal'),'best-portal'),('store',Path('/opt/store-portal'),'store-portal'))
CONTROL=Path('/root/rooney-residential-activation/scripts/residential-control.py')

def command(args,**kwargs):
    kwargs.setdefault('timeout',30)
    return subprocess.run(args,check=True,capture_output=True,text=True,**kwargs).stdout.strip()

def residential():
    if not CONTROL.is_file():raise RuntimeError('找不到现有家宽状态工具，未修改服务。')
    raw=json.loads(command(['/usr/bin/python3','-B',str(CONTROL),'status'],timeout=100))
    return {k:raw.get(k) for k in ('registered','rule_index','paused','sales_enabled')}

def service_config(service):
    raw=command(['systemctl','show',service,'-p','User','-p','Group','-p','DynamicUser','-p','UMask','-p','SupplementaryGroups'])
    return dict(line.split('=',1) for line in raw.splitlines() if '=' in line)

def group_info(users,create=False):
    try:group=grp.getgrnam(GROUP)
    except KeyError:
        if not create:
            if not shutil.which('groupadd'):raise RuntimeError('找不到 groupadd，未修改服务。')
            return None
        command(['groupadd','--system',GROUP]);group=grp.getgrnam(GROUP)
    if group.gr_gid==0 or set(group.gr_mem)-users:raise RuntimeError('专用授权组已有额外成员，停止以保持隔离。')
    return group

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

def put(path,data,mode,uid=0,gid=0):
    fd,name=tempfile.mkstemp(prefix=path.name+'.native-',dir=path.parent)
    try:
        with os.fdopen(fd,'wb') as stream:
            stream.write(data);stream.flush();os.fsync(stream.fileno());os.fchmod(stream.fileno(),mode);os.fchown(stream.fileno(),uid,gid)
        os.replace(name,path)
    finally:
        try:os.unlink(name)
        except FileNotFoundError:pass

def identity_check(service,before,gid):
    after=service_config(service)
    for key in ('User','Group','DynamicUser','UMask'):
        if after.get(key)!=before.get(key):raise RuntimeError('网站运行身份或原权限掩码发生变化。')
    if not set(before.get('SupplementaryGroups','').split())<=set(after.get('SupplementaryGroups','').split()):raise RuntimeError('已有附加权限组发生变化。')
    if GROUP not in after.get('SupplementaryGroups','').split():raise RuntimeError('授权共享组未生效。')
    pid=int(command(['systemctl','show',service,'-p','MainPID','--value']))
    lines=Path(f'/proc/{pid}/status').read_text().splitlines()
    groups=next(line.split(':',1)[1].split() for line in lines if line.startswith('Groups:'))
    if str(gid) not in groups:raise RuntimeError('网站进程没有获得专用授权组权限。')

def api(port,origin,path,body):
    opener=urllib.request.build_opener(urllib.request.ProxyHandler({}))
    request=urllib.request.Request(f'http://127.0.0.1:{port}'+path,data=json.dumps(body).encode(),headers={'Content-Type':'application/json','Origin':origin},method='POST')
    with opener.open(request,timeout=12) as response:return response.status,json.load(response)

def shared_acceptance():
    """Only disposable pending device grants; never member sessions or orders."""
    import base64
    records=[]
    try:
        sites=((8769,'https://best.rooney1225.win'),(8770,'https://store.rooney1225.win'))
        for creator,reader in ((sites[0],sites[1]),(sites[1],sites[0])):
            verifier=secrets.token_urlsafe(32)
            challenge=base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip('=')
            status,grant=api(*creator,'/api/client/auth/start',{'code_challenge_method':'S256','code_challenge':challenge})
            if status!=200:raise RuntimeError('授权测试记录创建失败。')
            request=grant['request_id'];records.append((hashlib.sha256(request.encode()).hexdigest(),challenge))
            status,value=api(*reader,'/api/client/auth/token',{'request_id':request,'device_code':grant['device_code'],'code_verifier':verifier})
            if status!=202 or value.get('status')!='pending':raise RuntimeError('跨站共享授权数据库验收失败。')
    finally:
        if records:
            with closing(sqlite3.connect(STATE/'authorization.sqlite3',timeout=8)) as db,db:
                for record in records:db.execute("DELETE FROM devices WHERE request=? AND challenge=? AND status='pending'",record)
    print('PASS：两个不同运行账号均可创建和读取共享授权，临时记录已清理；未登录真实用户')

def main():
    ap=argparse.ArgumentParser();ap.add_argument('--check',action='store_true');ap.add_argument('--execute',action='store_true');args=ap.parse_args()
    if args.check==args.execute:ap.error('请选择 --check 或 --execute')
    command(['/usr/bin/python3','-B',str(ROOT/'test_native_auth.py')],timeout=30)
    command(['/usr/bin/python3','-B',str(ROOT/'test_auth_permissions.py')],timeout=60)
    before=residential();prepared=[];users=set();protected={};configs={}
    permissions=Permissions()
    for site,app,service in SITES:
        path=app/'app.py';old=path.read_bytes();new=patched(old.decode()).encode()
        prepared.append((site,app,service,path,old,new));configs[service]=service_config(service)
        users.add(configs[service].get('User') or 'root')
        for name in ('residential.py','fleet.py','fulfillment.py'):
            p=app/name
            if not p.is_file():raise RuntimeError('找不到业务文件，停止。')
            protected[str(p)]=hashlib.sha256(p.read_bytes()).hexdigest()
        if command(['systemctl','is-active',service])!='active':raise RuntimeError('网站服务当前未运行，停止。')
    group_info(users)
    print('PASS：双站接口、不同用户共享权限及原家宽状态预检通过，保留 User/DynamicUser/UMask')
    if args.check:return
    lock=Path('/run/rooney-native-auth-deploy.lock').open('a')
    try:fcntl.flock(lock,fcntl.LOCK_EX|fcntl.LOCK_NB)
    except BlockingIOError:raise RuntimeError('另一个原生授权部署正在运行，请稍后重试。')
    for _,_,service,path,old,_ in prepared:
        if path.read_bytes()!=old or service_config(service)!=configs[service]:raise RuntimeError('预检后版本或配置发生变化，请重新运行。')
    backup=Path('/var/backups/best-portal')/('native-auth-v2-'+str(time.time_ns()));backup.mkdir(mode=0o700,parents=True)
    print('Backup:',backup,flush=True)
    originals=[];writes=[];stopped=False
    try:
        group=group_info(users,create=True)
        for site,app,service,path,old,new in prepared:
            target=backup/site;target.mkdir(mode=0o700)
            dropin=Path('/etc/systemd/system')/(service+'.service.d')/'60-native-auth.conf'
            for p,data in ((path,new),(app/'rooney_native.py',(ROOT/'rooney_native.py').read_bytes()),(dropin,f'[Service]\nSupplementaryGroups={GROUP}\nReadWritePaths={STATE}\n'.encode())):
                saved=p.read_bytes() if p.exists() else None
                info=p.stat() if p.exists() else None
                entry=(p,saved,info.st_mode&0o777 if info else 0o644,info.st_uid if info else 0,info.st_gid if info else 0)
                originals.append(entry);writes.append((entry,data))
                if saved is not None:(target/p.name).write_bytes(saved)
        stopped=True
        for _,_,service,_,_,_ in prepared:command(['systemctl','stop',service],timeout=90)
        try:permissions.prepare(STATE,group.gr_gid)
        finally:(backup/'permissions.json').write_text(json.dumps(permissions.saved))
        for (p,saved,mode,uid,gid),data in writes:
            p.parent.mkdir(parents=True,exist_ok=True)
            put(p,data,mode,uid,gid)
        command(['systemctl','daemon-reload'])
        for _,_,service,_,_,_ in prepared:command(['systemctl','start',service],timeout=90)
        for site,_,service,_,_,_ in prepared:
            if command(['systemctl','is-active',service])!='active':raise RuntimeError('网站服务启动失败。')
            identity_check(service,configs[service],group.gr_gid)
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
        shared_acceptance()
        for name,sha in protected.items():
            if hashlib.sha256(Path(name).read_bytes()).hexdigest()!=sha:raise RuntimeError('业务文件发生变化。')
        if residential()!=before:raise RuntimeError('家宽销售状态与部署前不一致。')
    except Exception as failure:
        rollback_errors=[]
        def attempt(action):
            try:action()
            except Exception as exc:rollback_errors.append(type(exc).__name__+': '+str(exc)[:180])
        if stopped:
            for _,_,service,_,_,_ in prepared:attempt(lambda service=service:command(['systemctl','stop',service],timeout=90))
        for path,saved,mode,uid,gid in reversed(originals):
            if saved is None:attempt(lambda path=path:path.unlink(missing_ok=True))
            else:attempt(lambda path=path,saved=saved,mode=mode,uid=uid,gid=gid:put(path,saved,mode,uid,gid))
        attempt(permissions.rollback)
        if originals:attempt(lambda:command(['systemctl','daemon-reload']))
        if stopped:
            for _,_,service,_,_,_ in prepared:attempt(lambda service=service:command(['systemctl','start',service],timeout=90))
        if rollback_errors:raise RuntimeError('原错误：'+str(failure)+'；回滚需检查：'+'; '.join(rollback_errors)+'；备份：'+str(backup)) from failure
        raise
    print('PASS：双站浏览器登录授权已安装，原运行用户及家宽状态保持原样。备份：',backup)

if __name__=='__main__':
    try:main()
    except Exception as exc:
        print('部署未完成：',type(exc).__name__,str(exc)[:240]);raise SystemExit(1)
