"""Generate distribution notices from cargo metadata --filter-platform x86_64-pc-windows-msvc.
Usage: cargo metadata --locked --format-version 1 --filter-platform x86_64-pc-windows-msvc > metadata.json
       python native/license-notices.py metadata.json
No network requests; original license text is preserved.
"""
import hashlib
import json
import sys
from pathlib import Path
root = Path(__file__).resolve().parent
metadata = json.loads(Path(sys.argv[1]).read_text())
nodes = {n['id']: n for n in metadata['resolve']['nodes']}
seen, todo = set(), [metadata['resolve']['root']]
while todo:
    ident = todo.pop()
    if ident in seen:
        continue
    seen.add(ident)
    todo.extend(d['pkg'] for d in nodes[ident]['deps'])
packages = [p for p in metadata['packages'] if p['id'] in seen and p['source']]
apache = next(Path(p['manifest_path']).parent/'LICENSE-APACHE' for p in packages if (Path(p['manifest_path']).parent/'LICENSE-APACHE').is_file())
chunks = ["Rooney's Proxy Native: third-party notices\nCargo.lock SHA256: " + hashlib.sha256((root/'Cargo.lock').read_bytes().replace(b'\r\n', b'\n')).hexdigest() + '\n\nSlint is used under its Royalty-free license 2.0. See Slint-LICENSE.md and the in-app AboutSlint attribution.\nMihomo license and corresponding source are provided separately.\nThis inventory also includes build-time and optional dependency packages.\n']
for p in sorted(packages, key=lambda p: (p['name'], p['version'])):
    folder = Path(p['manifest_path']).parent
    files = sorted(f for f in folder.iterdir() if f.is_file() and f.name.lower().startswith(('license', 'copying', 'notice')))
    if p.get('license_file'):
        path = folder/p['license_file']
        if path.is_file() and path not in files:
            files.append(path)
    if not files:
        expression = p.get('license') or ''
        if 'LicenseRef-Slint-Royalty-free-2.0' in expression:
            files = [root/'assets/Slint-LICENSE.md']
        elif 'Apache-2.0' in expression:
            files = [apache]
        else:
            fallback = {'BSL-1.0':'BSL-1.0.txt'}.get(expression)
            if p['name'] == 'rspolib': fallback = 'rspolib-MIT.txt'
            if p['name'] == 'taffy': fallback = 'taffy-MIT.txt'
            if p['name'] in ('skia-safe', 'skia-bindings'): fallback = 'skia-MIT.txt'
            if not fallback:
                raise RuntimeError('License text must be supplied for '+p['name'])
            files = [root/'license-fallback'/fallback]
    chunks.append('\n'+'='*72+'\n'+p['name']+' '+p['version']+'\nSPDX: '+str(p.get('license'))+'\nSource: '+str(p.get('repository') or p.get('homepage') or p['source'])+'\nAuthors: '+(', '.join(p.get('authors', [])) or '(see license text)')+'\n')
    for file in files:
        chunks.append('\n--- '+file.name+' ---\n'+file.read_text(encoding='utf-8', errors='replace')+'\n')
output = root/'assets/THIRD-PARTY-NOTICES.txt'
output.write_text('\n'.join(chunks), encoding='utf-8')
print('Preserved license texts for', len(packages), 'dependency packages;', output.stat().st_size, 'bytes')
