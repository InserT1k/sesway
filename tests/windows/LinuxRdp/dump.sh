#!/bin/bash
grep -A2 "RawKey" /tmp/xi.log | grep -E "RawKey|detail" | paste - - | awk '{print $4, $NF}' | head -80
tail -n 15 /var/log/xrdp.log
