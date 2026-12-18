# Embedded helper, executed by python3 -I on the selected host.
import hashlib, json, os, shutil, stat, subprocess, sys, tempfile, zipfile
from pathlib import Path

def regular(path):
    info = path.lstat()
    if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
        raise ValueError()
    return info

def pack(path):
    target = path.with_name(path.name + '.zip')
    written = False
    try:
        with target.open('xb') as out:
            written = True
            with zipfile.ZipFile(out, 'w', compression=zipfile.ZIP_DEFLATED) as archive:
                for index, item in enumerate([path] if not path.is_dir() else paths(path)):
                    if index > 10000 or item.is_symlink():
                        raise ValueError()
                    if not item.is_dir():
                        regular(item)
                    archive.write(item, item.relative_to(path.parent))
    except BaseException:
        if written:
            target.unlink(missing_ok=True)
        raise

def paths(path):
    yield path
    yield from path.rglob('*')

def unpack(path):
    regular(path)
    with zipfile.ZipFile(path) as archive:
        items = archive.infolist()
        if len(items)>10000 or sum(x.file_size for x in items)>2**31:
            raise ValueError()
        target = path.with_name(path.name+'.unpacked')
        target.mkdir(mode=0o700)
        try:
            for item in items:
                rel = Path(item.filename)
                if rel.is_absolute() or '..' in rel.parts or '\\' in item.filename or stat.S_ISLNK(item.external_attr >> 16):
                    raise ValueError()
                new = target / rel
                if item.is_dir():
                    new.mkdir(parents=True,exist_ok=True)
                else:
                    new.parent.mkdir(parents=True,exist_ok=True)
                    with archive.open(item) as src, new.open('xb') as out:
                        shutil.copyfileobj(src,out)
        except BaseException:
            shutil.rmtree(target)
            raise

def document(path):
    info = regular(path)
    if info.st_uid or info.st_mode & 0o7022 or info.st_size>524288:
        raise ValueError()
    for parent in path.parents:
        attrs = parent.lstat()
        if attrs.st_uid or attrs.st_mode & 0o022:
            raise ValueError()
    data = path.read_bytes()
    if b'\0' in data:
        raise ValueError()
    return dict(text=data.decode(), revision=hashlib.sha256(data).hexdigest())

def protected_parents(path):
    for parent in path.parents:
        info = parent.lstat()
        if not stat.S_ISDIR(info.st_mode) or info.st_uid or info.st_mode & 0o022:
            raise ValueError()

def identity(info):
    tag = (info.st_dev, info.st_ino, info.st_ctime_ns, info.st_uid, info.st_gid, info.st_mode)
    return hashlib.sha256(str(tag).encode()).hexdigest()

def data_file(path, info):
    return (path.parts[1] in ('srv','opt') and stat.S_ISREG(info.st_mode) and info.st_nlink == 1
            and not info.st_mode & 0o7111 and not os.listxattr(path, follow_symlinks=False))

def admin_files(path,p):
    if path.parts[1] not in ('etc','srv','opt'):
        raise ValueError()
    protected_parents(path)
    if p['op'] == 'sudoList':
        base = path.lstat()
        if not stat.S_ISDIR(base.st_mode) or base.st_uid or base.st_mode & 0o022:
            raise ValueError()
        rows = []
        for entry in path.iterdir():
            if len(rows) >= 5000:
                raise ValueError()
            if any(ord(c)<32 or 0xD800<=ord(c)<=0xDFFF for c in entry.name):
                continue
            try:
                info = entry.lstat()
                directory = stat.S_ISDIR(info.st_mode)
                if not directory and not stat.S_ISREG(info.st_mode):
                    continue
                if directory and (info.st_uid or info.st_mode & 0o022):
                    continue
                editable = (path.parts[1]=='etc' and entry.suffix in ('.conf','.ini','.cfg','.properties')
                            and not directory and not info.st_uid and info.st_nlink==1 and info.st_size<=524288
                            and not info.st_mode & 0o7022 and not os.listxattr(entry,follow_symlinks=False))
                rows.append(dict(name=entry.name, directory=directory, editable=editable,
                    mode=format(stat.S_IMODE(info.st_mode),'03o'), uid=info.st_uid, gid=info.st_gid,
                    change=data_file(entry,info), revision=identity(info)))
            except FileNotFoundError:
                continue
        return sorted(rows,key=lambda f:(not f['directory'],f['name'].lower()))
    import grp, pwd
    change = json.loads(p['text'])
    uid,gid,mode = change['uid'],change['gid'],change['mode']
    if any(type(i) is not int or not 0<=i<2**32-1 for i in (uid,gid)):
        raise ValueError()
    if not isinstance(mode,str) or len(mode)!=3 or not mode.isdigit() or int(mode,8)&0o113 or not int(mode,8)&0o400:
        raise ValueError()
    pwd.getpwuid(uid)
    grp.getgrgid(gid)
    original = regular(path)
    if not data_file(path,original) or identity(original)!=p['revision']:
        raise ValueError()
    fd = os.open(path,os.O_RDONLY|os.O_NONBLOCK|os.O_NOFOLLOW)
    try:
        if identity(os.fstat(fd))!=p['revision'] or os.listxattr(fd):
            raise ValueError()
        # Restrict access before a change of ownership. Avoid a permissive intermediate mode.
        os.fchmod(fd,0o600)
        os.fchown(fd,uid,gid)
        os.fchmod(fd,int(mode,8))
    finally:
        os.close(fd)
    return dict(ok=True)

def main(p):
    os.umask(0o077)
    path = Path(p['path'])
    if not path.is_absolute() or '..' in path.parts or path.resolve(strict=True)!=path or path == Path('/'):
        raise ValueError()
    op = p['op']
    if op in ('sudoList','sudoMode'):
        return admin_files(path,p)
    if op == 'zip':
        pack(path)
    elif op == 'unzip':
        unpack(path)
    elif op in ('sudoRead','sudoWrite'):
        if not path.is_relative_to('/etc') or path.suffix not in ('.conf','.ini','.cfg','.properties'):
            raise ValueError()
        old = document(path)
        if op == 'sudoRead':
            return old
        data = p['text'].encode()
        if len(data)>524288 or b'\0' in data or p['revision']!=old['revision']:
            raise ValueError()
        info = regular(path)
        if os.listxattr(path):
            raise ValueError()
        with tempfile.NamedTemporaryFile(dir=path.parent,delete=False) as tmp:
            staging = Path(tmp.name)
            try:
                tmp.write(data)
                tmp.flush()
                os.fsync(tmp.fileno())
                os.fchown(tmp.fileno(),0,info.st_gid)
                os.fchmod(tmp.fileno(),stat.S_IMODE(info.st_mode))
                if path == Path('/etc/nginx/nginx.conf'):
                    subprocess.run(['/usr/sbin/nginx','-t','-c',str(staging)],check=True,timeout=10)
                if document(path)!=old:
                    raise ValueError()
                with tempfile.NamedTemporaryFile(dir=path.parent,prefix='.'+path.name+'.',suffix='.bak',delete=False) as bak:
                    bak.write(old['text'].encode())
                    bak.flush()
                    os.fsync(bak.fileno())
                os.replace(staging,path)
            finally:
                staging.unlink(missing_ok=True)
        return document(path)
    else:
        raise ValueError()
    return dict(ok=True)

if __name__ == '__main__':
    try:
        print(json.dumps(main(json.load(sys.stdin)),ensure_ascii=False))
    except (KeyError,ValueError,TypeError,PermissionError,FileNotFoundError):
        print('hostdesk:unsafeFile',file=sys.stderr)
        sys.exit(2)
