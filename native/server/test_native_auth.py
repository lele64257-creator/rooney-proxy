"""Isolated authorization tests. No network, production DB, panel or service access."""
import base64
import hashlib
import importlib.util
import io
import json
import secrets
import sqlite3
import sys
import tempfile
import types
import unittest
from email.message import Message
from contextlib import closing
from pathlib import Path

class Tests(unittest.TestCase):
    def setUp(self):
        self.temp=tempfile.TemporaryDirectory()
        root=Path(self.temp.name)
        self.paths={s:root/(str(i)+'.sqlite3') for i,s in enumerate(('https://best.rooney1225.win','https://store.rooney1225.win'))}
        for path in self.paths.values():
            with closing(sqlite3.connect(path)) as db, db:
                db.executescript('CREATE TABLE members(email TEXT PRIMARY KEY,password TEXT,verified INTEGER); CREATE TABLE member_sessions(digest TEXT PRIMARY KEY,email TEXT,expires INTEGER); CREATE TABLE orders(id TEXT); INSERT INTO orders VALUES("preserved");')
                db.execute('INSERT INTO members VALUES(?,?,1)',('fixture@example.invalid','fixture-password-hash'))
        self.base=types.ModuleType('portal_base');self.base.ORIGIN=next(iter(self.paths));self.base.digest=lambda s:hashlib.sha256(s.encode()).hexdigest();self.base.allow_attempt=lambda *args:True
        self.base.connect=lambda:sqlite3.connect(self.paths[self.base.ORIGIN]);sys.modules['portal_base']=self.base
        spec=importlib.util.spec_from_file_location('test_rooney_native',Path(__file__).with_name('rooney_native.py'));self.mod=importlib.util.module_from_spec(spec);spec.loader.exec_module(self.mod);self.mod.STATE=root/'auth'/'state.sqlite3'
    def tearDown(self):self.temp.cleanup()
    def handler(self,data=None,logged_in=True,origin=None):
        base=self.base
        class Handler:
            path='/api/client/auth/token'
            def __init__(self):
                self.headers=Message();self.headers['Origin']=origin or base.ORIGIN;self.headers['Content-Type']='application/json';raw=json.dumps(data or {}).encode();self.headers['Content-Length']=str(len(raw));self.rfile=io.BytesIO(raw);self.wfile=io.BytesIO();self.sent={}
            def send_response(self,status):self.status=status
            def send_header(self,key,value):self.sent[key]=value
            def end_headers(self):pass
            def client_ip(self):return 'fixture-client'
            def member(self,db):return ('fixture@example.invalid',) if logged_in else None
        return Handler()
    def start(self):
        verifier=secrets.token_urlsafe(32);challenge=base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip('=')
        h=self.handler();self.mod.start(h,{'code_challenge_method':'S256','code_challenge':challenge});self.assertEqual(h.status,200);device=json.loads(h.wfile.getvalue());device['code_verifier']=verifier;return device
    def approve(self,d):
        h=self.handler();self.mod.approve(h,{'request_id':d['request_id'],'user_code':d['user_code']});self.assertEqual(h.status,200)
    def poll(self,d):
        h=self.handler();self.mod.token(h,{k:d[k] for k in ('request_id','device_code','code_verifier')});return h
    def test_one_time_pkce_and_session(self):
        d=self.start();self.assertEqual(self.poll(d).status,202)
        h=self.handler(logged_in=False);self.mod.approve(h,{'request_id':d['request_id'],'user_code':d['user_code']});self.assertEqual(h.status,401)
        self.approve(d)
        wrong=dict(d,code_verifier=secrets.token_urlsafe(32));self.assertEqual(self.poll(wrong).status,401)
        h=self.poll(d);self.assertEqual(h.status,200);self.assertIn('HttpOnly',h.sent['Set-Cookie']);self.assertIn('Secure',h.sent['Set-Cookie']);self.assertEqual(self.poll(d).status,401)
        with closing(self.base.connect()) as db, db:self.assertEqual(db.execute('SELECT count(*) FROM member_sessions').fetchone()[0],1);self.assertEqual(db.execute('SELECT * FROM orders').fetchall(),[('preserved',)])
    def test_cross_site_no_cookie_on_wrong_site(self):
        d=self.start();best=self.base.ORIGIN;self.base.ORIGIN='https://store.rooney1225.win';self.approve(d);self.base.ORIGIN=best
        h=self.poll(d);self.assertEqual(json.loads(h.wfile.getvalue())['status'],'approved');self.assertNotIn('Set-Cookie',h.sent)
        self.base.ORIGIN='https://store.rooney1225.win';self.assertEqual(self.poll(d).status,200)
    def test_password_change_invalidates_grant(self):
        d=self.start();self.approve(d)
        with closing(self.base.connect()) as db, db:db.execute('UPDATE members SET password="changed"')
        self.assertEqual(self.poll(d).status,401)
        with closing(self.base.connect()) as db, db:self.assertEqual(db.execute('SELECT count(*) FROM member_sessions').fetchone()[0],0)
    def test_expiry_and_device_secret(self):
        d=self.start();self.approve(d);self.assertEqual(self.poll(dict(d,device_code=secrets.token_urlsafe(32))).status,401)
        with closing(self.mod.db_connect()) as db, db:db.execute('UPDATE devices SET expires=0')
        self.assertEqual(self.poll(d).status,401)
    def test_origin_and_size(self):
        h=self.handler({'code_challenge':'x'},origin='https://untrusted.invalid');self.assertTrue(self.mod.handle_post(h,'/api/client/auth/start'));self.assertEqual(h.status,400)
        self.assertFalse(self.mod.handle_post(h,'/api/purchase'))
    def test_presence_only_trusted_origins(self):
        h=self.handler(origin='https://store.rooney1225.win');self.mod.presence(h);self.assertEqual(h.status,200);self.assertEqual(h.sent['Access-Control-Allow-Origin'],'https://store.rooney1225.win');self.assertTrue(json.loads(h.wfile.getvalue())['authenticated'])
        h=self.handler(origin='https://evil.invalid');self.mod.presence(h);self.assertEqual(h.status,403);self.assertNotIn('Access-Control-Allow-Origin',h.sent)
    def test_authorization_page_no_secrets(self):
        d=self.start();h=self.handler();h.path='/client/authorize?request='+d['request_id'];self.mod.page(h);body=h.wfile.getvalue().decode();self.assertEqual(h.status,200);self.assertNotIn(d['device_code'],body);self.assertNotIn(d['code_verifier'],body);self.assertIn('frame-ancestors',h.sent['Content-Security-Policy'])
if __name__=='__main__':unittest.main()
