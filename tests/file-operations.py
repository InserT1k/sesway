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

# Simulate kubectl using only a temporary executable and a private pipe.
import os, subprocess, sys
with tempfile.TemporaryDirectory() as tmp:
    tool = Path(tmp)/"kubectl"
    tool.write_text("""#!/usr/bin/env python3
import sys, time
assert sys.argv[1:] == ["--context=qa", "--namespace=default", "--kubeconfig=/config", "port-forward", "--address=127.0.0.1", "pod/app", ":80"]
print("Forwarding from 127.0.0.1:43210 -> 80", flush=True)
time.sleep(7)
""")
    tool.chmod(0o700)
    with subprocess.Popen([sys.executable, "-I", "src/HostDesk.Ssh/Linux/forward.py",
                           "qa", "default", "/config", "app", "80"], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, env={**os.environ, "PATH":tmp+os.pathsep+os.environ["PATH"]}) as child:
        assert child.stdout.readline() == b"43210\n"
        child.stdin.close()
        assert child.wait(timeout=5) == 0
