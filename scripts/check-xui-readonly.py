"""Read-only local upgrade/network checks; no credentials or client identities printed."""
import collections, ipaddress, json, pathlib, subprocess

def run(args, timeout=12):
    try:
        p=subprocess.run(args, capture_output=True, text=True, timeout=timeout)
        return p.returncode,p.stdout.strip()
    except (OSError,subprocess.TimeoutExpired):return -1,''

for exe in ['/usr/local/x-ui/x-ui','/usr/local/x-ui/bin/xray-linux-amd64']:
    code,out=run([exe,'-v' if exe.endswith('/x-ui') else 'version'])
    print(pathlib.Path(exe).name,'version:',out.splitlines()[0][:160] if out else 'unavailable')
print('x-ui service:',run(['systemctl','is-active','x-ui'])[1])
config=pathlib.Path('/usr/local/x-ui/bin/config.json')
try:
    c=json.loads(config.read_text())
    for i in c.get('inbounds',[]):
        print('inbound',json.dumps({'tag':i.get('tag'),'port':i.get('port'),'protocol':i.get('protocol'),'client_count':len(i.get('settings',{}).get('clients',[]))},ensure_ascii=False))
    for o in c.get('outbounds',[]):
        print('outbound',json.dumps({'tag':o.get('tag'),'protocol':o.get('protocol'),'domainStrategy':o.get('settings',{}).get('domainStrategy'),'sockoptStrategy':o.get('streamSettings',{}).get('sockopt',{}).get('domainStrategy'),'sendThrough_configured':bool(o.get('sendThrough'))},ensure_ascii=False))
    print('PureIP rules:',sum(r.get('outboundTag')=='pureIP' for r in c.get('routing',{}).get('rules',[])))
except (OSError,ValueError,TypeError):print('runtime config unavailable')
code,out=run(['ip','-j','-6','address','show','scope','global'])
try:print('host global IPv6 count:',sum(len(i.get('addr_info',[])) for i in json.loads(out)))
except ValueError:print('host global IPv6 count: unknown')
print('IPv6 default route present:',bool(run(['ip','-6','route','show','default'])[1]))
for family in ['-4','-6']:
    code,out=run(['curl','-q',family,'--noproxy','*','--silent','--fail','--connect-timeout','4','--max-time','8','https://api64.ipify.org'])
    try:address=ipaddress.ip_address(out);print('host direct',family,'PASS',str(address))
    except ValueError:print('host direct',family,'unavailable; curl exit',code)
code,out=run(['journalctl','-u','x-ui','--since','15 minutes ago','--no-pager','-o','cat'])
print('recent log counts:',json.dumps({k:sum(k in line.lower() for line in out.splitlines()) for k in ['error','fatal','failed','certificate','timeout']}))
print('Host checks do not prove proxy tunnel, quota, subscription or residential exit health.')
