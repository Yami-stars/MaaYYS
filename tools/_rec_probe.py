import json
from pathlib import Path
import cv2, numpy as np

LIB = Path('data/avatar_templates/feat')
idx = json.loads((LIB/'index.json').read_text(encoding='utf-8'))

def imread(p):
    return cv2.imdecode(np.fromfile(str(p), dtype=np.uint8), cv2.IMREAD_UNCHANGED)

orb = cv2.ORB_create(nfeatures=1200, fastThreshold=6)
db = []
for it in idx:
    for rel in it['files']:
        kp, des = orb.detectAndCompute(imread(LIB/rel), None)
        if des is not None and len(kp) >= 8:
            db.append((it['name'], des))
print('库', len(db), flush=True)

bf = cv2.BFMatcher(cv2.NORM_HAMMING)
def rank(patch):
    big = cv2.resize(patch, (patch.shape[1]*3, patch.shape[0]*3), interpolation=cv2.INTER_CUBIC)
    _kp, des = orb.detectAndCompute(big, None)
    sc = {}
    for name, d2 in db:
        m = bf.knnMatch(des, d2, k=2)
        good = sum(1 for x in m if len(x)==2 and x[0].distance < 0.75*x[1].distance)
        sc[name] = max(sc.get(name,0), good)
    return sorted(sc.items(), key=lambda kv:-kv[1])[:3]

shot = imread('<用户目录>/.workbuddy/clipboard-images/clipboard-2026-11-27T16-34-07-176Z-48848c78.jpg')
g = cv2.cvtColor(shot, cv2.COLOR_BGR2GRAY)
boxes = [('鲤鱼精',(822,80,892,152)), ('金鱼姬',(906,80,982,152)),
         ('海坊主',(996,80,1070,152)), ('河童',(1084,80,1166,152))]
for truth,(x0,y0,x1,y1) in boxes:
    top = rank(g[y0:y1, x0:x1])
    ok = '✅' if top[0][0]==truth else '❌'
    print(f'{ok} {truth}: ' + '  '.join(f'{n}:{s}' for s,n in top), flush=True)
