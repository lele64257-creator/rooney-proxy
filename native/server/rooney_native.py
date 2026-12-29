"""Additive browser/device authorization for native clients. No panel/quota mutations.
The only business write is an ordinary member_sessions row after browser approval,
PKCE verification, password-version recheck and a one-time claim.
"""
import base64
import hashlib
import html
import hmac
import json
import os
import re
import secrets
import sqlite3
import stat
import time
from contextlib import closing
from pathlib import Path
from urllib.parse import parse_qs, urlsplit

import portal_base as base

ORIGINS = ('https://best.rooney1225.win', 'https://store.rooney1225.win')
STATE = Path(os.environ.get('ROONEY_NATIVE_AUTH_STATE', '/var/lib/rooney-native-auth/authorization.sqlite3'))
TTL = 300
TOKEN = re.compile(r'\A[A-Za-z0-9_-]{43}\Z')


def digest(value):
    return hashlib.sha256(value.encode()).hexdigest()


def db_connect():
    STATE.parent.mkdir(parents=True, exist_ok=True, mode=0o700)
    # A default ACL grants the dedicated auth group access even with service UMask=0077.
    # SQLite's own default CREATE mode is 0644, so create the file explicitly as 0660.
    fd = os.open(STATE, os.O_RDWR | os.O_CREAT | getattr(os, 'O_NOFOLLOW', 0), 0o660)
    try:
        if not stat.S_ISREG(os.fstat(fd).st_mode):
            raise ValueError('Invalid authorization database file')
    finally:
        os.close(fd)
    db = sqlite3.connect(STATE, timeout=8)
    db.execute('''CREATE TABLE IF NOT EXISTS devices (
        request TEXT PRIMARY KEY, device TEXT NOT NULL, challenge TEXT NOT NULL,
        code TEXT NOT NULL, expires INTEGER NOT NULL, status TEXT NOT NULL DEFAULT 'pending',
        origin TEXT, email TEXT, proof TEXT)''')
    db.commit()
    return db


def respond(handler, status, payload, content_type='application/json; charset=utf-8', cookie=None, nonce=None, cors=None):
    body = json.dumps(payload, ensure_ascii=False).encode() if not isinstance(payload, bytes) else payload
    handler.send_response(status)
    handler.send_header('Content-Type', content_type)
    handler.send_header('Content-Length', str(len(body)))
    handler.send_header('Cache-Control', 'no-store')
    handler.send_header('Referrer-Policy', 'no-referrer')
    handler.send_header('X-Content-Type-Options', 'nosniff')
    handler.send_header('Content-Security-Policy', "default-src 'none'; connect-src 'self' " + " ".join(ORIGINS) + "; " +
                        (f"script-src 'nonce-{nonce}'; style-src 'nonce-{nonce}'; " if nonce else '') +
                        "base-uri 'none'; form-action 'none'; frame-ancestors 'none'")
    if cors:
        handler.send_header('Access-Control-Allow-Origin', cors)
        handler.send_header('Access-Control-Allow-Credentials', 'true')
        handler.send_header('Vary', 'Origin')
    if cookie:
        handler.send_header('Set-Cookie', cookie)
    handler.end_headers()
    handler.wfile.write(body)


def error(handler, status, message):
    respond(handler, status, {'error': message})


def read_body(handler):
    if handler.headers.get('Origin') != base.ORIGIN or handler.headers.get_content_type() != 'application/json':
        raise ValueError
    size = int(handler.headers.get('Content-Length', '0'))
    if not 0 < size <= 4096:
        raise ValueError
    data = json.loads(handler.rfile.read(size))
    if not isinstance(data, dict):
        raise ValueError
    return data


def start(handler, data):
    if data.get('code_challenge_method') != 'S256' or not TOKEN.fullmatch(str(data.get('code_challenge', ''))):
        return error(handler, 400, '授权参数无效。')
    if not base.allow_attempt('native-start', handler.client_ip(), 10, 300) or not base.allow_attempt('native-start-all', 'all', 100, 60):
        return error(handler, 429, '登录请求过于频繁，请稍后重试。')
    request, device = secrets.token_urlsafe(32), secrets.token_urlsafe(32)
    code = ''.join(secrets.choice('ABCDEFGHJKLMNPQRSTUVWXYZ23456789') for _ in range(8))
    with closing(db_connect()) as db, db:
        db.execute('DELETE FROM devices WHERE expires<=?', (int(time.time()),))
        db.execute('INSERT INTO devices(request,device,challenge,code,expires) VALUES(?,?,?,?,?)',
                   (digest(request), digest(device), data['code_challenge'], code, int(time.time())+TTL))
    respond(handler, 200, dict(request_id=request, device_code=device, user_code=code,
                              verification_uri=base.ORIGIN+'/client/authorize?request='+request,
                              expires_in=TTL, interval=3))


def approve(handler, data):
    request = data.get('request_id', '')
    if not isinstance(request, str) or not TOKEN.fullmatch(request):
        return error(handler, 400, '授权编号无效。')
    with closing(base.connect()) as members:
        member = handler.member(members)
        if not member:
            return error(handler, 401, '请先在浏览器登录。')
        row = members.execute('SELECT password FROM members WHERE email=? AND verified=1', (member[0],)).fetchone()
        if not row:
            return error(handler, 401, '登录已失效。')
        with closing(db_connect()) as db, db:
            db.execute('BEGIN IMMEDIATE')
            current = db.execute('SELECT code FROM devices WHERE request=? AND expires>? AND status=?',
                                 (digest(request), int(time.time()), 'pending')).fetchone()
            if not current or not hmac.compare_digest(current[0], str(data.get('user_code', ''))):
                return error(handler, 400, '授权已失效，或确认代码不正确。')
            db.execute("UPDATE devices SET status='approved',origin=?,email=?,proof=? WHERE request=?",
                       (base.ORIGIN, member[0], digest(row[0]), digest(request)))
    respond(handler, 200, {'ok': True})


def token(handler, data):
    request, device, verifier = (data.get(k, '') for k in ('request_id', 'device_code', 'code_verifier'))
    if not all(isinstance(x, str) for x in (request, device, verifier)) or not TOKEN.fullmatch(request) or not TOKEN.fullmatch(device) or not re.fullmatch(r'[A-Za-z0-9_-]{43,128}', verifier):
        return error(handler, 400, '授权参数无效。')
    if not base.allow_attempt('native-poll', handler.client_ip(), 120, 60):
        return error(handler, 429, '请稍后重试。')
    with closing(db_connect()) as db, db:
        db.execute('BEGIN IMMEDIATE')
        row = db.execute('SELECT device,challenge,expires,status,origin,email,proof FROM devices WHERE request=?', (digest(request),)).fetchone()
        challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip('=')
        if not row or row[2] <= int(time.time()) or not hmac.compare_digest(row[0], digest(device)) or not hmac.compare_digest(row[1], challenge):
            return error(handler, 401, '授权已失效。')
        if row[3] == 'pending':
            return respond(handler, 202, {'status': 'pending'})
        if row[3] != 'approved':
            return error(handler, 401, '授权已使用，请重新登录。')
        if row[4] not in ORIGINS:
            return error(handler, 401, '授权入口无效。')
        if row[4] != base.ORIGIN:
            return respond(handler, 200, {'status': 'approved', 'origin': row[4]})
        with closing(base.connect()) as members, members:
            members.execute('BEGIN IMMEDIATE')
            saved = members.execute('SELECT password FROM members WHERE email=? AND verified=1', (row[5],)).fetchone()
            if not saved or not hmac.compare_digest(digest(saved[0]), row[6]):
                db.execute("UPDATE devices SET status='invalid' WHERE request=?", (digest(request),))
                return error(handler, 401, '账户已变更，请重新登录。')
            session = 'rp.'+secrets.token_urlsafe(32)
            ttl = 90*86400
            members.execute('INSERT INTO member_sessions VALUES(?,?,?)', (base.digest(session), row[5], int(time.time())+ttl))
            db.execute("UPDATE devices SET status='used',email=NULL,proof=NULL WHERE request=?", (digest(request),))
            # Commit the one-time claim first. A crash can require a new login, never replay a grant.
            db.commit()
        respond(handler, 200, {'status': 'complete', 'origin': base.ORIGIN},
                cookie=f'__Host-best_user={session}; Path=/; Max-Age={ttl}; Secure; HttpOnly; SameSite=Strict')


PAGE = '''<!doctype html><html lang="zh-CN"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>授权 Rooney's Proxy</title>
<style nonce="NONCE">body{font:16px/1.7 system-ui;background:#fafaf9;color:#161616;padding:8vh 20px}main{max-width:480px;margin:auto;background:white;border:1px solid #ddd;border-radius:20px;padding:32px}button,a{padding:12px 18px;border:1px solid #222;border-radius:10px;display:inline-block;margin:8px 0;color:#161616;background:white}button{cursor:pointer}b{font-size:26px;letter-spacing:4px}</style>
<main><h1>登录 Rooney's Proxy 客户端</h1><p>只有当你刚刚在客户端发起登录时，才应继续。请核对客户端显示的代码：</p><b>CODE</b><p id="state">正在检查网页登录状态…</p><a href="/login" target="_blank" rel="noopener">在浏览器登录</a><br><a href="OTHER/client/authorize?request=REQUEST">使用另一个账号入口继续</a><p><label><input id="confirm" type="checkbox">代码与我正在使用的客户端一致</label></p><button id="approve" disabled>确认授权客户端</button><p id="result"></p></main>
<script nonce="NONCE">const id="REQUEST",code="CODE";let member=false;const started=Date.now();
async function check(){if(Date.now()-started>300000){clearInterval(timer);document.querySelector('#state').textContent='授权等待已过期，请在客户端重新开始。';return;}try{const r=await fetch('/api/me',{credentials:'same-origin',cache:'no-store'});member=r.ok;if(member){const data=await r.json();document.querySelector('#state').textContent='当前账号：'+data.email;}else{document.querySelector('#state').textContent='请点击上方登录，完成后返回本页。';try{const peer=await fetch('OTHER/api/client/auth/presence',{credentials:'include',cache:'no-store'});if(peer.ok&&(await peer.json()).authenticated){location.replace('OTHER/client/authorize?request=REQUEST');return;}}catch{}}}catch{document.querySelector('#state').textContent='暂时无法检查登录状态。';}document.querySelector('#approve').disabled=!member||!document.querySelector('#confirm').checked;}
document.querySelector('#confirm').onchange=()=>document.querySelector('#approve').disabled=!member||!document.querySelector('#confirm').checked;
document.querySelector('#approve').onclick=async()=>{document.querySelector('#approve').disabled=true;try{const r=await fetch('/api/client/auth/approve',{method:'POST',credentials:'same-origin',headers:{'Content-Type':'application/json'},body:JSON.stringify({request_id:id,user_code:code})});if(!r.ok)throw Error();clearInterval(timer);document.querySelector('#result').textContent='授权完成，请返回客户端。此页面可以关闭。';}catch{document.querySelector('#result').textContent='授权失败，请刷新本页或在客户端重新发起登录。';}};
check();const timer=setInterval(check,2500);</script></html>'''


def page(handler):
    request = parse_qs(urlsplit(handler.path).query).get('request', [''])[0]
    if not TOKEN.fullmatch(request):
        return error(handler, 400, '授权编号无效。')
    with closing(db_connect()) as db:
        row = db.execute('SELECT code FROM devices WHERE request=? AND expires>? AND status=?',
                         (digest(request), int(time.time()), 'pending')).fetchone()
    if not row:
        return error(handler, 400, '授权已失效或已处理，请在客户端重新开始。')
    nonce = secrets.token_urlsafe(24)
    other = next(s for s in ORIGINS if s != base.ORIGIN)
    body = PAGE.replace('NONCE', nonce).replace('CODE', html.escape(row[0])).replace('REQUEST', request).replace('OTHER', other)
    respond(handler, 200, body.encode(), 'text/html; charset=utf-8', nonce=nonce)


def native_package(handler, download):
    folder = Path('/var/lib/rooney-clients/rooney-native')
    try:
        info = json.loads((folder/'current.json').read_text())
        if not re.fullmatch(r'\d{1,5}\.\d{1,5}\.\d{1,5}', info['version']) or not re.fullmatch('[a-f0-9]{64}', info['sha256']):
            raise ValueError
        if info['name'] != f"RooneyProxyNative-Setup-{info['version']}.exe" or info['file'] != info['sha256']+'.exe':
            raise ValueError
        path = folder/info['file']
        if type(info['size']) is not int or not 1024 <= info['size'] <= 128*1024*1024 or path.stat().st_size != info['size']:
            raise ValueError
    except (OSError, ValueError, KeyError, TypeError):
        return error(handler, 404, '原生客户端更新尚未发布。')
    if not download:
        return respond(handler, 200, {k: info[k] for k in ('version','sha256','size')})
    with closing(base.connect()) as db:
        if not handler.member(db):
            return error(handler, 401, '请先登录。')
    handler.send_response(200)
    handler.send_header('Content-Type', 'application/octet-stream')
    handler.send_header('Content-Length', str(info['size']))
    handler.send_header('Cache-Control', 'no-store')
    handler.send_header('Content-Disposition', 'attachment; filename="'+info['name']+'"')
    handler.end_headers()
    with path.open('rb') as stream:
        while chunk := stream.read(65536):
            handler.wfile.write(chunk)


def presence(handler):
    origin = handler.headers.get('Origin')
    if origin and origin not in ORIGINS:
        return error(handler, 403, '请求来源无效。')
    with closing(base.connect()) as db:
        authenticated = bool(handler.member(db))
    respond(handler, 200, {'authenticated': authenticated}, cors=origin if origin in ORIGINS else None)


def handle_get(handler, path):
    if path not in ('/client/authorize','/api/client/native-version','/api/client/native-download','/api/client/auth/presence'):
        return False
    try:
        if base.ORIGIN not in ORIGINS:
            return error(handler, 503, '授权服务配置异常。') or True
        if path == '/api/client/auth/presence':
            presence(handler)
        elif path == '/client/authorize':
            page(handler)
        else:
            native_package(handler, path.endswith('native-download'))
    except (OSError, sqlite3.Error, ValueError):
        error(handler, 503, '授权服务暂不可用。')
    return True


def handle_post(handler, path):
    actions = {'/api/client/auth/start': start, '/api/client/auth/approve': approve, '/api/client/auth/token': token}
    if path not in actions:
        return False
    try:
        if base.ORIGIN not in ORIGINS:
            raise ValueError
        data = read_body(handler)
        actions[path](handler, data)
    except (ValueError, TypeError, KeyError, json.JSONDecodeError):
        error(handler, 400, '授权请求格式无效。')
    except (OSError, sqlite3.Error):
        error(handler, 503, '授权服务暂不可用，请重新登录。')
    return True
