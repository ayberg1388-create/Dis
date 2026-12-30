"""Имитатор KD-C1 на псевдотерминале. python3 fake_radio.py <ссылка> <образ> [режим] [seed]
Режимы: ok, flaky (потери/искажения/задержки/невход в режим), t (KD-C1T), echo, silent, badwrite, unknown"""
import os, pty, random, select, sys, time, tty
link, path = sys.argv[1:3]
mode = sys.argv[3] if len(sys.argv) > 3 else "ok"
rnd = random.Random(int(sys.argv[4]) if len(sys.argv) > 4 else 1)
mem = bytearray(open(path, "rb").read()[:0x400])
m, s = pty.openpty(); tty.setraw(m); tty.setraw(s)
if os.path.islink(link): os.unlink(link)
os.symlink(os.ttyname(s), link)
flaky = mode == "flaky"
magic = b"TUOGRGS" if mode == "t" else b"PROGRGS"
ident = {"t": bytes.fromhex("000000000000f875"), "unknown": b"P99999\xf8\xff"}.get(mode, b"P32073\xf8\xff")
def save(): open(path, "wb").write(mem)
def rx(n, t=1.0):
    b = b""
    while len(b) < n:
        if not select.select([m], [], [], t)[0]: return b
        c = os.read(m, 1)
        if mode == "echo": os.write(m, c)
        if flaky and rnd.random() < .002: continue
        b += c
    return b
def tx(b):
    if flaky:
        if rnd.random() < .02: b = b[:-1]
        if rnd.random() < .03 and len(b) > 8:
            b = bytearray(b); b[rnd.randrange(4, len(b))] ^= 1 << rnd.randrange(8); b = bytes(b)
    os.write(m, b)
buf = b""; bad = 2
while True:
    c = rx(1, 3600)
    if mode in ("echo", "silent"): continue
    buf = (buf + c)[-7:]
    if buf != magic: continue
    buf = b""
    if flaky and rnd.random() < .5: tx(b"\x00\xf3"); continue
    tx(b"\x06")
    if rx(1) != b"\x02": continue
    tx(ident)
    if rx(1) != b"\x06": continue
    if mode != "t":
        tx(b"\x06")
        if rx(1) != b"\x07": continue
        tx(b"\x4e")
    print("session", flush=True)
    while True:
        c = rx(1, 5)
        if c in (b"E", b""): break
        if c not in (b"R", b"W"): continue
        h = rx(3)
        if len(h) < 3: break
        a, n = h[0] << 8 | h[1], h[2]
        if c == b"R":
            tx(b"W" + h + bytes(mem[a:a + n]))
            if rx(1) != b"\x06": break
            if mode != "t": tx(b"\x06")
        else:
            d = rx(n)
            if len(d) < n: break
            assert a + n <= 0x180, "запись вне разрешённой области"
            if mode == "badwrite" and bad: bad -= 1; d = bytes(n)
            mem[a:a + n] = d; save(); print("write %04x" % a, flush=True); time.sleep(.01); tx(b"\x06")
    time.sleep(.3)  # перезапуск рации
    while select.select([m], [], [], 0)[0]: os.read(m, 256)
