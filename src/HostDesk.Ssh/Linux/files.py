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

def main(p):
    os.umask(0o077)
    path = Path(p['path'])
    if not path.is_absolute() or '..' in path.parts or path.resolve(strict=True)!=path or path == Path('/'):
        raise ValueError()
    op = p['op']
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
    print(json.dumps(main(json.load(sys.stdin)),ensure_ascii=False))
