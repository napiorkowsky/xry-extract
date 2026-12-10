#!/usr/bin/env python3
"""Wyciaga z 'XAMN Viewer.exe' (.NET single-file bundle) biblioteki potrzebne XryExtract:
XryCore.dll, XryCoreClr.dll, Ijwhost.dll i runtime VC++ do katalogu lib/.
Uzycie:  python setup_libs.py "D:\\sciezka\\XAMN Viewer.exe"
"""
import mmap, os, struct, sys, zlib

SIG = bytes.fromhex("8b1202b96a612038727b930214d7a03213f5b9e6efae3318ee3b2dce24b36aae")
NEEDED = {"XryCore.dll", "XryCoreClr.dll", "Ijwhost.dll", "msvcp140.dll", "vcruntime140.dll", "vcruntime140_1.dll"}

def main(exe, out):
    with open(exe, "rb") as f:
        m = mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ)
        i = m.find(SIG)
        if i < 0:
            sys.exit("To nie jest bundle .NET single-file (brak sygnatury).")
        p = struct.unpack("<q", m[i - 8:i])[0]
        major, minor, n = struct.unpack("<III", m[p:p + 12]); p += 12

        def s7():
            nonlocal p
            l = sh = 0
            while True:
                b = m[p]; p += 1; l |= (b & 0x7F) << sh; sh += 7
                if b < 0x80: break
            r = m[p:p + l].decode("utf-8"); p += l
            return r

        s7(); p += 16
        if major >= 2: p += 24
        os.makedirs(out, exist_ok=True)
        found = set()
        for _ in range(n):
            off, size = struct.unpack("<qq", m[p:p + 16]); p += 16
            csize = 0
            if major >= 6:
                csize = struct.unpack("<q", m[p:p + 8])[0]; p += 8
            p += 1
            name = s7()
            if "/" in name or name not in NEEDED or name in found:
                continue
            data = m[off:off + (csize or size)]
            if csize: data = zlib.decompress(data, -15)
            with open(os.path.join(out, name), "wb") as o: o.write(data)
            found.add(name)
            print("  ", name, len(data), "B")
        missing = NEEDED - found
        if missing:
            sys.exit("Nie znaleziono: " + ", ".join(sorted(missing)))
        print("OK ->", out)

if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit(__doc__)
    main(sys.argv[1], os.path.join(os.path.dirname(os.path.abspath(__file__)), "lib"))
