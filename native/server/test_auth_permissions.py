"""Real Linux ACL/SQLite acceptance using disposable files and isolated identities."""
from contextlib import closing
import grp
import importlib.util
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import sys
import tempfile
import time
import types
import unittest
from auth_permissions import Permissions

ROOT=Path(__file__).resolve().parent
GID=62001
ACTOR='''import importlib.util,os,sys,types
from contextlib import closing
from pathlib import Path
sys.modules['portal_base']=types.ModuleType('portal_base')
spec=importlib.util.spec_from_file_location('fixture_auth',Path(__file__).with_name('rooney_native.py'));m=importlib.util.module_from_spec(spec);spec.loader.exec_module(m)
m.STATE=Path(sys.argv[1])/'authorization.sqlite3'
assert os.geteuid()!=0
assert next(x.split(':',1)[1].strip() for x in Path('/proc/self/status').read_text().splitlines() if x.startswith('Umask:'))=='0077'
try:
 with closing(m.db_connect()) as db,db:
  db.execute('CREATE TABLE IF NOT EXISTS fixture_seen (uid INTEGER)')
  db.execute('INSERT INTO fixture_seen VALUES(?)',(os.geteuid(),))
 if len(sys.argv)>2 and sys.argv[2]=='deny':raise AssertionError('Unauthorised identity gained access')
except PermissionError:
 if len(sys.argv)<=2 or sys.argv[2]!='deny':raise
print('PASS isolated identity')
'''

@unittest.skipUnless(sys.platform.startswith('linux') and getattr(os,'geteuid',lambda:1)()==0,'Linux root identity fixture')
class Tests(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory(prefix='rooney-auth-acl-')
        self.outer=Path(self.tmp.name);self.outer.chmod(0o711)
        self.state=self.outer/'auth';self.perms=Permissions();self.perms.prepare(self.state,GID)
        (self.outer/'actor.py').write_text(ACTOR);(self.outer/'actor.py').chmod(0o644)
        shutil.copyfile(ROOT/'rooney_native.py',self.outer/'rooney_native.py');(self.outer/'rooney_native.py').chmod(0o644)
    def tearDown(self):self.tmp.cleanup()
    def actor(self,uid,allowed=True,code=None):
        read,write=os.pipe();pid=os.fork()
        if pid==0:
            os.close(read)
            try:
                os.setgroups([GID] if allowed else []);os.setgid(uid);os.setuid(uid);os.umask(0o077)
                if code is None:
                    subprocess.run([sys.executable,'-B',str(self.outer/'actor.py'),str(self.state)]+([] if allowed else ['deny']),check=True,capture_output=True,text=True)
                else:exec(code,{'state':self.state})
                os.write(write,b'ok');os._exit(0)
            except BaseException as exc:
                detail=getattr(exc,'stderr',None) or repr(exc)
                os.write(write,str(detail).encode()[:5000]);os._exit(1)
        os.close(write);message=os.read(read,6000);os.close(read);_,status=os.waitpid(pid,0)
        self.assertEqual(os.waitstatus_to_exitcode(status),0,message.decode())
    def test_distinct_users_restrictive_umask_and_denied_outsider(self):
        for uid in (61001,61002,61001):self.actor(uid)
        self.actor(61003,allowed=False)
        with closing(sqlite3.connect(self.state/'authorization.sqlite3')) as db:
            self.assertEqual(db.execute('SELECT uid FROM fixture_seen').fetchall(),[(61001,),(61002,),(61001,)])
        self.assertEqual(self.state.stat().st_uid,0)
        self.assertFalse(self.state.stat().st_mode&7)
    def test_wal_remains_shared_while_another_uid_holds_connection(self):
        self.actor(61001)
        pid=os.fork()
        if pid==0:
            try:
                os.setgroups([GID]);os.setgid(61001);os.setuid(61001);os.umask(0o077)
                with closing(sqlite3.connect(self.state/'authorization.sqlite3',timeout=5)) as db:
                    db.execute('PRAGMA journal_mode=WAL');db.execute('INSERT INTO fixture_seen VALUES(61001)');db.commit()
                    # Signals live in the shared ACL directory, never outside it.
                    (self.state/'ready').write_text('ready')
                    for _ in range(100):
                        if (self.state/'release').exists():break
                        time.sleep(.05)
                    else:raise RuntimeError('fixture release timeout')
                os._exit(0)
            except BaseException:os._exit(1)
        try:
            for _ in range(100):
                if (self.state/'ready').exists():break
                time.sleep(.05)
            else:self.fail('WAL writer readiness failed')
            self.actor(61002)
        finally:
            (self.state/'release').write_text('release');_,status=os.waitpid(pid,0)
        self.assertEqual(os.waitstatus_to_exitcode(status),0)
    def test_existing_private_database_is_repaired_and_acl_rollback_preserves_data(self):
        path=self.state/'authorization.sqlite3'
        with closing(sqlite3.connect(path)) as db,db:db.execute('CREATE TABLE preserved(value TEXT)');db.execute("INSERT INTO preserved VALUES('unchanged')")
        path.chmod(0o600)
        repair=Permissions();repair.prepare(self.state,GID)
        self.actor(61002)
        repair.rollback()
        self.assertEqual(path.stat().st_mode&0o777,0o600)
        with closing(sqlite3.connect(path)) as db:self.assertEqual(db.execute('SELECT * FROM preserved').fetchall(),[('unchanged',)])
    def test_symlink_is_rejected_and_does_not_modify_target(self):
        target=self.outer/'private';target.write_text('preserve');target.chmod(0o600)
        (self.state/'authorization.sqlite3').symlink_to(target)
        with self.assertRaises(RuntimeError):Permissions().prepare(self.state,GID)
        self.assertEqual(target.read_text(),'preserve');self.assertEqual(target.stat().st_mode&0o777,0o600)
    def test_default_acl_and_original_directory_metadata_are_restored(self):
        directory=self.outer/'existing';directory.mkdir(mode=0o700)
        before=os.stat(directory)
        manager=Permissions();manager.prepare(directory,GID);manager.rollback()
        after=directory.stat();self.assertEqual((before.st_uid,before.st_gid,before.st_mode),(after.st_uid,after.st_gid,after.st_mode))
        fd=os.open(directory,os.O_RDONLY)
        try:self.assertEqual(manager._attr(fd,'system.posix_acl_default'),None)
        finally:os.close(fd)

@unittest.skipUnless(sys.platform.startswith('linux') and getattr(os,'geteuid',lambda:1)()==0 and os.environ.get('ROONEY_SYSTEMD_TEST')=='1','CI-only systemd identity fixture')
class SystemdTests(unittest.TestCase):
    def test_actual_dynamic_users_and_private_service_namespace(self):
        self.assertTrue(Path('/run/systemd/system').is_dir(),'CI must provide a real systemd manager')
        group='rooney-auth-check-'+str(os.getpid())
        subprocess.run(['groupadd','--system',group],check=True)
        try:
            gid=grp.getgrnam(group).gr_gid
            with tempfile.TemporaryDirectory(prefix='rooney-auth-systemd-',dir='/run') as temp:
                outer=Path(temp);outer.chmod(0o711);state=outer/'auth';Permissions().prepare(state,gid)
                (outer/'actor.py').write_text(ACTOR);(outer/'actor.py').chmod(0o644)
                shutil.copyfile(ROOT/'rooney_native.py',outer/'rooney_native.py');(outer/'rooney_native.py').chmod(0o644)
                for name,allowed in (('one',True),('two',True),('one',True),('outsider',False)):
                    args=['systemd-run','--quiet','--wait','--pipe','--collect','-p','DynamicUser=yes','-p','User=rp-auth-'+name,'-p','UMask=0077','-p','PrivateTmp=yes','-p','ProtectSystem=strict','-p','ReadWritePaths='+str(state)]
                    if allowed:args += ['-p','SupplementaryGroups='+group]
                    args += ['/usr/bin/python3','-B',str(outer/'actor.py'),str(state)]+([] if allowed else ['deny'])
                    result=subprocess.run(args,capture_output=True,text=True,timeout=25)
                    self.assertEqual(result.returncode,0,result.stdout+result.stderr)
                with closing(sqlite3.connect(state/'authorization.sqlite3')) as db:self.assertEqual(db.execute('SELECT count(*) FROM fixture_seen').fetchone()[0],3)
        finally:subprocess.run(['groupdel',group],check=True)

if __name__=='__main__':unittest.main()
