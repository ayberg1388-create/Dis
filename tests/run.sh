#!/bin/bash
# Прогон на имитаторе рации (параллельно): tests/run.sh <образ RT22/KD-C1 .img>
export LANG=C.UTF-8 IMG=$(realpath "$1"); cd "$(dirname "$0")"; export W=$(mktemp -d); trap 'rm -rf $W' EXIT
gcc -shared -fPIC -o $W/shim.so modem_shim.c -ldl && mcs -langversion:6 -out:$W/t.exe Tests.cs ../src/Image.cs ../src/Radio.cs || exit 1
mono $W/t.exe codec "$IMG" || exit 1
one() {
  m=${1%:*}; D=$W/$1; mkdir $D; cp "$IMG" $D/mem
  python3 fake_radio.py $D/tty $D/mem $m ${1#*:} >$D/radio.log 2>&1 & P=$!; sleep .5
  mode=prog; [[ $m == silent || $m == echo ]] && mode=fail
  LD_PRELOAD=$W/shim.so timeout 100 mono $W/t.exe $mode $D/tty $D/bk >$D/out 2>&1; rc=$?; kill $P; wait $P 2>/dev/null
  if [ $rc != 0 ]; then echo "FAIL $1"; cat $D/out $D/radio.log; return 1; fi
  if [ $mode = fail ]; then cmp $D/mem "$IMG" && echo "PASS $1: $(grep -A1 Диагноз $D/out | tr '\n' ' ')"; return; fi
  python3 - $D/mem "$IMG" <<'P' && echo "PASS $1  обрывов: $(grep -c Обрыв $D/out)  повторных записей: $(grep -c 'Не совпало' $D/out)"
import sys
a=open(sys.argv[1],'rb').read(); b=open(sys.argv[2],'rb').read()
assert a[0x10:0x110]==bytes.fromhex('2506604425066044ffffffff00008000')*16, a[0x10:0x20].hex()
assert a[0x110:0x400]==b[0x110:0x400] and a[:0x10]==b[:0x10], 'лишние изменения'
P
}
export -f one
printf '%s\n' ok:1 t:1 unknown:1 badwrite:1 silent:1 echo:1 $(seq -f 'flaky:%g' 1 ${N:-12}) | xargs -P 6 -I{} bash -c 'one {}'
