"""Prepares an update for installed Gizmos: make_update.py <app folder> <version> <notes file> <output folder>"""
import sys, os, json, hashlib, zipfile
app, version, notes, out = sys.argv[1:5]
os.makedirs(out, exist_ok=True)
sha = lambda p: hashlib.sha256(open(p, 'rb').read()).hexdigest()
skip = lambda n: n.endswith(('.pdb', '.xml')) or n == 'Microsoft.Web.WebView2.WinForms.dll'
files = sorted(os.path.relpath(os.path.join(d, n), app).replace('\\', '/') for d, _, names in os.walk(app) for n in names if not skip(n))
name = f'gizmo-{version}.zip'
with zipfile.ZipFile(os.path.join(out, name), 'w', zipfile.ZIP_DEFLATED, compresslevel=9) as z:
    for f in files: z.write(os.path.join(app, f), f)
part = {'Url': name, 'Size': os.path.getsize(os.path.join(out, name)), 'Sha256': sha(os.path.join(out, name)),
        'Files': [{'Path': f, 'Sha256': sha(os.path.join(app, f))} for f in files]}
manifest = {'Version': version, 'Notes': open(notes, encoding='utf-8-sig').read().strip(), 'Parts': [part]}
json.dump(manifest, open(os.path.join(out, 'update.json'), 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
print(f'{len(files)} files, {part["Size"] / 1048576:.2f} MB')
