"""Narrow Linux ACLs for a shared authorization DB; no portal data permissions."""
import base64
import ctypes
import ctypes.util
import errno
import os
import stat
from pathlib import Path

GROUP = 'rooney-native-auth'
STATE = Path('/var/lib/rooney-native-auth')
ACL_ACCESS = 0x8000
ACL_DEFAULT = 0x4000
ATTRS = ('system.posix_acl_access', 'system.posix_acl_default')

class Permissions:
    def __init__(self):
        name = ctypes.util.find_library('acl')
        if not name:
            raise RuntimeError('找不到 Linux libacl，尚未修改服务。')
        self.lib = ctypes.CDLL(name, use_errno=True)
        self.lib.acl_from_text.argtypes = [ctypes.c_char_p]
        self.lib.acl_from_text.restype = ctypes.c_void_p
        self.lib.acl_set_fd.argtypes = [ctypes.c_int, ctypes.c_void_p]
        self.lib.acl_set_fd.restype = ctypes.c_int
        self.lib.acl_set_file.argtypes = [ctypes.c_char_p, ctypes.c_int, ctypes.c_void_p]
        self.lib.acl_set_file.restype = ctypes.c_int
        self.lib.acl_free.argtypes = [ctypes.c_void_p]
        self.lib.acl_free.restype = ctypes.c_int
        self.saved = []

    @staticmethod
    def text(gid, directory):
        rights = 'rwx' if directory else 'rw-'
        return f'u::{rights},g::---,g:{int(gid)}:{rights},m::{rights},o::---'

    def _set(self, fd, path, text, default=False):
        acl = self.lib.acl_from_text(text.encode())
        if not acl:
            raise OSError(ctypes.get_errno(), 'ACL 解析失败')
        try:
            result = self.lib.acl_set_file(os.fsencode(path), ACL_DEFAULT, acl) if default else self.lib.acl_set_fd(fd, acl)
            if result != 0:
                raise OSError(ctypes.get_errno(), '授权目录 ACL 设置失败')
        finally:
            self.lib.acl_free(acl)

    @staticmethod
    def _attr(fd, key):
        try:
            return base64.b64encode(os.getxattr(fd, key)).decode()
        except OSError as exc:
            if exc.errno == errno.ENODATA:
                return None
            raise

    def apply(self, path, gid, directory=False):
        path = Path(path)
        created = False
        if directory and not path.exists():
            path.mkdir(mode=0o700)
            created = True
        fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
        try:
            info = os.fstat(fd)
            if not (stat.S_ISDIR(info.st_mode) if directory else stat.S_ISREG(info.st_mode)):
                raise RuntimeError('授权状态路径类型异常，未跟随链接。')
            snapshot = dict(path=str(path), created=created, directory=directory,
                            device=info.st_dev, inode=info.st_ino, uid=info.st_uid,
                            gid=info.st_gid, mode=stat.S_IMODE(info.st_mode),
                            attrs={key:self._attr(fd,key) for key in ATTRS if directory or key==ATTRS[0]})
            self.saved.append(snapshot)
            if directory:
                os.fchown(fd, 0, 0)
            text = self.text(gid, directory)
            self._set(fd, path, text)
            if directory:
                self._set(fd, path, text, default=True)
        finally:
            os.close(fd)

    def prepare(self, state, gid):
        state = Path(state)
        self.apply(state, gid, directory=True)
        for suffix in ('', '-wal', '-shm', '-journal'):
            path = state/('authorization.sqlite3'+suffix)
            if path.is_symlink():
                raise RuntimeError('授权数据库路径不能是符号链接。')
            if path.exists():
                try:
                    self.apply(path, gid)
                except FileNotFoundError:
                    if not suffix:
                        raise

    def rollback(self):
        errors = []
        for saved in reversed(self.saved):
            path = Path(saved['path'])
            if saved['created']:
                # Never delete newly written authorization records during rollback.
                try:
                    path.rmdir()
                except OSError as exc:
                    if exc.errno not in (errno.ENOENT, errno.ENOTEMPTY): errors.append(str(exc))
                continue
            try:
                fd = os.open(path, os.O_RDONLY | os.O_NOFOLLOW | os.O_NONBLOCK)
                try:
                    info = os.fstat(fd)
                    if (info.st_dev,info.st_ino)!=(saved['device'],saved['inode']): continue
                    os.fchown(fd,saved['uid'],saved['gid'])
                    os.fchmod(fd,saved['mode'])
                    for key,value in saved['attrs'].items():
                        if value is not None:
                            os.setxattr(fd,key,base64.b64decode(value))
                        else:
                            try:os.removexattr(fd,key)
                            except OSError as exc:
                                if exc.errno!=errno.ENODATA:raise
                finally:os.close(fd)
            except FileNotFoundError:pass
            except OSError as exc:errors.append(str(exc))
        if errors:raise RuntimeError('权限回滚需检查：'+'; '.join(errors))
