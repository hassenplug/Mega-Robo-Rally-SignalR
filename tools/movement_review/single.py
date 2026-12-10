# Forward distance from ONE cross seam: the peak nearest where a seam ~105 mm ahead would be,
# Z = f*h/(y - vy) with the camera's focal length. Validated against the two-corner detector.
import json, csv, re, statistics as st
res = json.load(open('peaks.json')); focal = json.load(open('focal.json'))
plus = {r[0]: r for r in csv.reader(open('../pluses/pluses.csv'))}
H = 480
out = []
for r in res:
    f = focal.get(r['host'])
    if not f or not r['peaks']: continue
    F = f * r['h']
    y_exp = r['vy'] + F / 105.0
    cand = [y for y in r['peaks'] if abs((y - r['vy']) - (y_exp - r['vy'])) <= 0.35 * (y_exp - r['vy'])]
    if not cand: continue
    y = min(cand, key=lambda y: abs(y - y_exp))
    z = F / (y - r['vy'])
    out.append(dict(f=r['f'], host=r['host'], y=y, z=z))
print('trusted seam frames', len(res), ' with a cross seam near the expected row', len(out))
# against the two-corner detector, where it read the same frame
pairs = [(o, plus[o['f']]) for o in out if o['f'] in plus and plus[o['f']][1] == '1']
dy = [o['y'] - float(p[4]) * H for o, p in pairs]
print('frames both read: %d; seam row minus corner row: median %+.1f px, |p90| %.1f px' % (len(pairs), st.median(dy), sorted(abs(x) for x in dy)[int(len(dy) * .9)]))
near = [x for x in dy if abs(x) <= 6]
print('  within 6 px: %d of %d' % (len(near), len(dy)))
zs = sorted(o['z'] for o in out)
print('distance to the cross seam: median %.1f mm, p10-p90 %.1f-%.1f mm' % (st.median(zs), zs[len(zs) // 10], zs[len(zs) * 9 // 10]))
json.dump(out, open('single.json', 'w'))
