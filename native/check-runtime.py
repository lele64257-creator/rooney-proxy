"""Inspect the actual PE import tables; refuse an installer needing extra VC DLLs."""
import struct
import sys
from pathlib import Path

def imports(path):
    data = Path(path).read_bytes()
    def values(fmt, offset):
        return struct.unpack_from(fmt, data, offset)
    if data[:2] != b'MZ':
        raise ValueError('Not a PE executable')
    pe, = values('<I', 0x3c)
    if data[pe:pe+4] != b'PE\0\0':
        raise ValueError('Bad PE header')
    count, = values('<H', pe+6)
    opt_size, = values('<H', pe+20)
    opt = pe+24
    if values('<H', opt)[0] != 0x20b:
        raise ValueError('Expected Windows x64 PE32+')
    image_base, = values('<Q', opt+24)
    section = opt+opt_size
    sections = []
    for index in range(count):
        virtual_size, rva, raw_size, raw = values('<IIII', section+index*40+8)
        sections.append((rva, max(virtual_size, raw_size), raw))
    def offset(rva):
        for address, size, raw in sections:
            if address <= rva < address+size:
                return raw+rva-address
        raise ValueError('Unmapped PE address')
    def name(rva):
        start = offset(rva)
        end = data.index(0, start, start+256)
        return data[start:end].decode('ascii').lower()
    result = set()
    for directory, width, name_offset in ((1, 20, 12), (13, 32, 4)):
        rva, size = values('<II', opt+112+directory*8)
        if not rva:
            continue
        start = offset(rva)
        for index in range(min(size//width+1, 2048)):
            entry = start+index*width
            raw = data[entry:entry+width]
            if not any(raw):
                break
            pointer, = values('<I', entry+name_offset)
            if directory == 13 and not values('<I', entry)[0] & 1:
                pointer -= image_base
            result.add(name(pointer))
    return result

if __name__ == '__main__':
    dlls = imports(sys.argv[1])
    blocked = [name for name in dlls if name.startswith(('vcruntime', 'msvcp', 'concrt', 'vcamp')) or 'webview2' in name]
    if blocked:
        raise SystemExit('Non-system runtime dependencies remain: '+', '.join(sorted(blocked)))
    print('PASS: no external VC runtime or WebView DLL imports; Windows imports: '+', '.join(sorted(dlls)))
