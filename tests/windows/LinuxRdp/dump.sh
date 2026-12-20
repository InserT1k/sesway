#!/bin/bash
grep -E "^EVENT type|detail:" /tmp/xi.log | sed -E 's/EVENT type [0-9]+ \((Raw[A-Za-z]+)\)/\1/; s/ *detail: //' | paste -d' ' - - | head -60
