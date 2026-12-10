import csv, re, sys, statistics as st, json
sys.path.insert(0, '.')
from cross import cross_seams
H = 480
seams = [r for r in csv.reader(open('../seams/all.csv')) if len(r) == 7]
plus = {r[0]: r for r in csv.reader(open('../pluses/pluses.csv'))}
res = []
for f, vx, vy, bl, br, tr, side in seams:
    if tr != '1': continue
    vx, vy, bl, br = map(float, (vx, vy, bl, br))
    peaks = cross_seams('/home/mrr/images/phase/' + f, vx, vy, bl, br)
    host = re.search(r'(AIM-[0-9A-F]+)', f).group(1)
    res.append(dict(f=f, host=host, vy=vy * H, h=76.2 / (br - bl), peaks=[p[0] for p in peaks]))
json.dump(res, open('peaks.json', 'w'))
# focal length per camera from two consecutive seams (only where Z1 lands near the cluster)
fs = {}
for r in res:
    p = r['peaks']
    if len(p) < 2: continue
    y1, y2 = p[0], p[1]; ratio = (y1 - r['vy']) / (y2 - r['vy'])
    if ratio <= 1.05: continue
    z1 = 76.2 / (ratio - 1)
    if 70 <= z1 <= 140: fs.setdefault(r['host'], []).append((y1 - r['vy']) * z1 / r['h'])
for h, v in sorted(fs.items()):
    print('%-14s two-seam frames %3d  focal length median %.0f px (p10-p90 %.0f-%.0f)' % (h, len(v), st.median(v), sorted(v)[len(v) // 10], sorted(v)[len(v) * 9 // 10]))
json.dump({h: st.median(v) for h, v in fs.items()}, open('focal.json', 'w'))
