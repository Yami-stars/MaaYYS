"""已废弃（2026-11-28）：目标库 data/avatar_templates 已删除，本脚本仅为方法备份，
现在用的是 build_bust_jpg.py + build_match_templates.py + build_official_avatars.py。

用生成的 feat 模板验证 12 张真实卡片的排名。"""
import json
from pathlib import Path

import cv2
import numpy as np

COLS = [46 + 78 * i for i in range(4)]
ROWS = [152 + 92 * i for i in range(3)]
W, H = 74, 80
LIB = Path('data/avatar_templates/feat')


def imread(p):
    return cv2.imdecode(np.fromfile(str(p), dtype=np.uint8), cv2.IMREAD_UNCHANGED)


shot = imread('data/avatar_templates/_calib/式神录_935x527.png')
if shot.ndim == 3 and shot.shape[2] == 4:
    shot = cv2.cvtColor(shot, cv2.COLOR_BGRA2BGR)
g = cv2.cvtColor(shot, cv2.COLOR_BGR2GRAY)
cards = [((ci, ri), g[y:y + H, x:x + W]) for ri, y in enumerate(ROWS) for ci, x in enumerate(COLS)]

idx = json.loads((LIB / 'index.json').read_text(encoding='utf-8'))
orb = cv2.ORB_create(nfeatures=1200, fastThreshold=6)
db = []
for it in idx:
    for rel in it['files']:
        im = imread(LIB / rel)
        kp, des = orb.detectAndCompute(im, None)
        if des is not None and len(kp) >= 8:
            db.append((it['name'], des))
print(f'特征库 {len(db)} 张', flush=True)

bf = cv2.BFMatcher(cv2.NORM_HAMMING)
res = []
for key, patch in cards:
    big = cv2.resize(patch, (W * 3, H * 3), interpolation=cv2.INTER_CUBIC)
    _kp, des = orb.detectAndCompute(big, None)
    sc = {}
    for name, d2 in db:
        m = bf.knnMatch(des, d2, k=2)
        good = sum(1 for x in m if len(x) == 2 and x[0].distance < 0.75 * x[1].distance)
        sc[name] = max(sc.get(name, 0), good)
    top = sorted(sc.items(), key=lambda kv: -kv[1])[:3]
    r = top[0][1] / max(1, top[1][1])
    res.append({'cell': key, 'top': top, 'ratio': round(r, 2)})
    print(f'  {key} {top[0][0]}:{top[0][1]} vs {top[1][0]}:{top[1][1]} 倍率={r:.2f}', flush=True)

ok = sum(1 for x in res if x['ratio'] >= 2)
print(f'\n倍率>=2 的卡: {ok}/12')
Path('data/avatar_templates/_calib/eval_feat.json').write_text(
    json.dumps(res, ensure_ascii=False, indent=1), encoding='utf-8')
