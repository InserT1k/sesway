from pathlib import Path
import tempfile, runpy, zipfile
ops = runpy.run_path('src/HostDesk.Ssh/Linux/files.py')
with tempfile.TemporaryDirectory() as tmp:
    root = Path(tmp).resolve()
    item = root/'example'
    item.write_bytes(b'a' * 12345)
    ops['pack'](item)
    ops['unpack'](root/'example.zip')
    assert (root/'example.zip.unpacked'/'example').read_bytes()==item.read_bytes()
    with zipfile.ZipFile(root/'unsafe.zip','w') as archive:
        archive.writestr('../escape',b'bad')
    try:
        ops['unpack'](root/'unsafe.zip')
        raise AssertionError()
    except ValueError:
        assert not (root/'escape').exists()
