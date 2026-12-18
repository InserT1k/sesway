"""Keep a loopback-only kubectl process alive while the SSH channel is active."""
import os
import re
import select
import subprocess
import sys
import time

context, namespace, config, name, port = sys.argv[1:]
args = ["kubectl", "--context="+context, "--namespace="+namespace]
if config:
    args.append("--kubeconfig="+config)
args += ["port-forward", "--address=127.0.0.1", "pod/"+name, ":"+port]
with subprocess.Popen(args, stdin=subprocess.DEVNULL, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL) as proc:
    try:
        deadline = time.monotonic()+30
        pending = b""
        while time.monotonic() < deadline and proc.poll() is None:
            ready, _, _ = select.select([0, proc.stdout], [], [], 1)
            if 0 in ready:
                if not os.read(0, 256):
                    break
                deadline = time.monotonic()+30
            if proc.stdout in ready:
                chunk = os.read(proc.stdout.fileno(), 4096)
                if not chunk:
                    break
                if pending is not None:
                    pending += chunk
                    if len(pending) > 8192:
                        break
                    if b"\n" in pending:
                        match = re.fullmatch(rb"Forwarding from 127\.0\.0\.1:(\d+) -> \d+", pending.splitlines()[0])
                        if not match:
                            break
                        print(int(match.group(1)), flush=True)
                        pending = None
    finally:
        if proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(timeout=3)
            except subprocess.TimeoutExpired:
                proc.kill()
