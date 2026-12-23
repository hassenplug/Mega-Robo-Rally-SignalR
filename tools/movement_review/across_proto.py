"""Across prototype (BOARD_AWARE_ALIGNMENT_DESIGN.md, "Across prototype", 2026-12-22).

A belt running across the robot's view (or a turn or merge whose side edges are dark, or a pit) hides the column
seams in the square ahead: the black band runs up to them. But the column seams carry on into the square beyond,
and when that square's side seams are readable (plain tile, flag, ...) the camera sees them there. So: the belt
reading (belt_proto.py: lines with light floor 4.5 mm either side, a pair a square apart or one seam, the camera
height fixed at 46.2 mm, as in the game) over the rows of the square beyond (BEYOND_NEAR-BEYOND_FAR mm from the
camera) instead of the square ahead. The board's layout (board-{id}-{time}.json) says what the square beyond and
its neighbours are.

Checked against: the two-seam reading on plain squares (sanity), the detector's own two-seam reading on the
frames it trusts but the board check blocks, the robot's next picture, and frames by eye.

Usage: python3 -I across_proto.py ONESEAM_CSV [--draw N]
"""
import glob, json, os, random, re, statistics as st, sys
from collections import defaultdict
from PIL import Image, ImageDraw
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))   # python3 -I leaves the script's folder out
import belt_proto as B
from one_seam import load, inliers, both, pct, stats, size, light, turn, side_seams, MOVE_LOG, csv

H = 46.2                          # SeamDetector.BeltCameraHeightMm
BEYOND_NEAR, BEYOND_FAR = 110, 175  # the square beyond: its near seam is ~104 mm from the camera, its far one ~180
DIRS = {'Up': 1, 'Right': 2, 'Down': 3, 'Left': 4}
STEP = {1: (0, -1), 2: (1, 0), 3: (0, 1), 4: (-1, 0)}   # Up is toward row 0
PHASE = '/home/mrr/images/phase/'


def boards():
    """board id -> [(time 'YYYY-MM-DD HH:MM:SS', {(x, y): 'type:rotation'})], oldest first."""
    out = defaultdict(list)
    for f in sorted(glob.glob(PHASE + 'board-*.json')):
        m = re.search(r'board-(\d+)-(\d{8})-(\d{6})\.json', f)
        t = f'{m[2][:4]}-{m[2][4:6]}-{m[2][6:]} {m[3][:2]}:{m[3][2:4]}:{m[3][4:]}'
        j = json.load(open(f))
        out[int(m[1])].append((t, {(s['x'], s['y']): f"{s['type']}:{s['rotation']}" for s in j['squares']}))
    return out


def grid_for(B_, r):
    v = [g for t, g in B_.get(int(r['board_id'] or -1), []) if t <= r['time']]
    return v[-1] if v else None


def beyond(grid, r):
    """(code of the square beyond, (left readable, right readable)) or None."""
    f = DIRS.get(r['facing'])
    if f is None or not r['x']: return None
    x, y = int(r['x']), int(r['y'])
    dx, dy = STEP[f]
    p2 = (x + 2 * dx, y + 2 * dy)
    c2 = grid.get(p2, 'off')
    if c2 == 'off': return c2, (False, False)
    sides = []
    for k in (-1, 1):
        s = turn(f, k); ox, oy = STEP[s]
        nb = grid.get((p2[0] + ox, p2[1] + oy), 'off')
        sides.append(bool(light(c2, s)) and light(nb, turn(s, 2)) is not False)
    return c2, tuple(sides)


def far_reading(r):
    """The belt reading over the rows of the square beyond: (side mm, method, centre share) or (None, why, None)."""
    t = r['t']
    if not t['vx0'] or not t['vx1']: return None, 'no vanishing point', None
    B.Z_NEAR, B.Z_FAR = BEYOND_NEAR, BEYOND_FAR
    try:
        im = B.half_luma(r['frame'])
        s0, m0 = B.reading(im, float(t['vx0']), float(t['vy0']), inliers(t['lines0']), H)
        s1, m1 = B.reading(im, float(t['vx1']), float(t['vy1']), inliers(t['lines1']), H)
        v = both(s0, s1)
        if v is None: return None, m0 if s0 is None else m1 if s1 is None else 'samplings disagree', None
        return v, (m0 if m0 == m1 else 'pair' if 'pair' in (m0, m1) else m0), B.centre_share(r, v)
    finally:
        B.Z_NEAR, B.Z_FAR = 50, 100


def kind(code):
    if code in ('', 'off'): return 'off'
    t = int(code.split(':')[0])
    return 'belt' if B.is_belt(t) else 'pit' if t == 40 else 'plain' if t in (0, 200) else 'flag/start/reboot' if t in (100, 110, 120) else 'other'


def main():
    P, _ = load(sys.argv[1])
    BD = boards()
    ok = bad = 0
    for r in P:
        r['h'] = H
        g = grid_for(BD, r)
        r['b2'] = beyond(g, r) if g else None
        if g and r['x'] and r['facing'] in DIRS:     # the board files agree with the logged square ahead?
            dx, dy = STEP[DIRS[r['facing']]]
            if g.get((int(r['x']) + dx, int(r['y']) + dy), 'off') == r['sq_ahead']: ok += 1
            else: bad += 1
    print(f'Board files against the logged square ahead: {ok} agree, {bad} differ')
    F = [r for r in P if r['sides'] is not None and r['b2'] is not None]
    for r in F:
        r['far'], r['how'], r['centre'] = far_reading(r) if r['b2'][1] == (True, True) else (None, 'square beyond not readable', None)

    # 1. Sanity: plain square ahead, trusted two-seam reading, square beyond readable.
    V = [r for r in F if not r['check'] and r['two'] is not None and r['sides'] == (True, True)
         and kind(r['sq_ahead']) == 'plain' and r['b2'][1] == (True, True)]
    print(f'\nPlain square ahead, trusted, square beyond readable ({len(V)}): far reading against the two-seam reading')
    print('  ' + stats([r['far'] - r['two'] for r in V if r['far'] is not None]) + '   no reading %d' % sum(r['far'] is None for r in V))
    print('  by method: ' + ', '.join(f'{k} {v}' for k, v in B._count(r['how'] for r in V).items()))
    c = [r['centre'] for r in V if r['centre'] is not None]
    print('  column middle beyond (plain), share of light: p1 %.2f p5 %.2f median %.2f' % (pct(c, .01), pct(c, .05), st.median(c)))

    # 2. Where the game reads nothing today: the square ahead's side seams unreadable.
    print('\nSquare ahead with a side seam unreadable (end-of-phase frames), by what it is:')
    G = [r for r in F if not r['check'] and r['sides'] != (True, True)]
    for k in ('belt', 'pit', 'other', 'off'):
        R = [r for r in G if kind(r['sq_ahead']) == k]
        if not R: continue
        rd = [r for r in R if r['b2'][1] == (True, True)]
        got = [r for r in rd if r['far'] is not None]
        print(f'  {k:6s}: {len(R)} frames, square beyond readable {len(rd)}, read {len(got)}: |side| ' + size([r['far'] for r in got]))
        if rd: print('     by method: ' + ', '.join(f'{a} {b}' for a, b in sorted(B._count(r['how'] for r in rd).items(), key=lambda x: -x[1])))
        tr = [r for r in got if r['t']['trusted'] == '1']
        if tr: print(f'     the detector trusted {len(tr)} of them: far - two-seam ' + stats([r['far'] - float(r['t']['side_mm']) for r in tr]))
    print('  belt frames read today (belt reading in the game): %d; of them the far reading also reads %d: far - belt '
          % (sum(1 for r in G if r.get('belt_side_mm')), sum(1 for r in G if r.get('belt_side_mm') and r['far'] is not None))
          + stats([r['far'] - float(r['belt_side_mm']) for r in G if r.get('belt_side_mm') and r['far'] is not None]))
    cg = [r['centre'] for r in G if r['far'] is not None and r['centre'] is not None]
    print('  column middle beyond: p1 %.2f p5 %.2f median %.2f; under 0.75: %d' % (pct(cg, .01), pct(cg, .05), st.median(cg), sum(x < .75 for x in cg)))
    print('  column middle beyond, by what the square beyond is (median, share under 0.75):')
    for k in ('plain', 'flag/start/reboot', 'belt', 'other'):
        c = [r['centre'] for r in G if r['far'] is not None and r['centre'] is not None and kind(r['b2'][0]) == k]
        if c: print(f'     {k:18s} n {len(c):4d}  median %.2f  under 0.75 %d%%' % (st.median(c), round(100 * sum(x < .75 for x in c) / len(c))))

    # 2b. Belts running across the view: both side edges of the square ahead dark (straight belt across, or a turn
    # or merge whose sides run out), as against belts along the view, which the in-game belt reading covers.
    def across(r):
        f = DIRS[r['facing']]
        return kind(r['sq_ahead']) == 'belt' and not light(r['sq_ahead'], turn(f, -1)) and not light(r['sq_ahead'], turn(f, 1))
    A = [r for r in G if across(r)]
    rd = [r for r in A if r['b2'][1] == (True, True)]
    got = [r for r in rd if r['far'] is not None]
    print(f'\nBelt across the view ({len(A)} frames): square beyond readable {len(rd)}, read {len(got)}: |side| ' + size([r['far'] for r in got]))
    print('  what the square beyond is when not readable: ' + ', '.join(
        f'{a} {b}' for a, b in sorted(B._count(kind(r['b2'][0]) + ('' if r['b2'][0] == 'off' else ' (' + '/'.join('ok' if x else 'no' for x in r['b2'][1]) + ')')
                                               for r in A if r['b2'][1] != (True, True)).items(), key=lambda x: -x[1])))
    tr = [r for r in got if r['t']['trusted'] == '1']
    if tr: print(f'  the detector trusted {len(tr)}: far - two-seam ' + stats([r['far'] - float(r['t']['side_mm']) for r in tr]))

    # 2c. Only one side of the square beyond readable: read anyway, keep a pair or a single seam on that side.
    O = [r for r in G if kind(r['sq_ahead']) == 'belt' and r['b2'][0] != 'off' and r['b2'][1] in ((True, False), (False, True))]
    for r in O:
        v, how, _ = far_reading(r)
        good = 'left seam' if r['b2'][1] == (True, False) else 'right seam'
        r['far1'], r['how1'] = (v, how) if v is not None and how in ('pair', good) else (None, how if v is None else 'seam on the unreadable side')
    got1 = [r for r in O if r['far1'] is not None]
    print(f'\nBelt ahead, one side of the square beyond readable ({len(O)}): read {len(got1)}: |side| ' + size([r['far1'] for r in got1]))
    print('  by method: ' + ', '.join(f'{a} {b}' for a, b in sorted(B._count(r['how1'] for r in O).items(), key=lambda x: -x[1])))
    tr = [r for r in got1 if r['t']['trusted'] == '1']
    if tr: print(f'  the detector trusted {len(tr)}: far - two-seam ' + stats([r['far1'] - float(r['t']['side_mm']) for r in tr]))
    print('  plain squares (sanity set) by method, far - two-seam:')
    for m in ('pair', 'left seam', 'right seam'):
        print(f'     {m:10s} ' + stats([r['far'] - r['two'] for r in V if r['how'] == m and r['far'] is not None]))

    # 2d. Per game day: belt pictures the near belt reading (oneseam's belt_side_mm) misses that the far one reads.
    print('\nPer day: end-of-phase pictures / belt ahead, sides unreadable / near belt reading / far reading only (>= 5 mm):')
    day = defaultdict(lambda: [0, 0, 0, 0, 0])
    for r in P:
        if r['check'] or r['sides'] is None: continue
        d = day[r['time'][:10]]; d[0] += 1
        if r['sides'] == (True, True) or kind(r['sq_ahead']) != 'belt': continue
        d[1] += 1
        if r['t'].get('belt_side_mm'): d[2] += 1; continue
        far = r.get('far') if r.get('far') is not None else r.get('far1')
        if far is not None: d[3] += 1; d[4] += abs(far) >= 5
    for k in sorted(day): print('  %s  %5d %5d %5d %5d (%d)' % (k, *day[k]))

    # 3. Next picture: same robot and facing, only drives between, the first not nudged.
    moves = defaultdict(list)
    for m in csv.DictReader(open(MOVE_LOG)): moves[m['host']].append(m)
    seq = defaultdict(list)
    for r in P:
        if not r['check'] and r['sides'] is not None: seq[r['host']].append(r)
    res = defaultdict(list)
    def val(r):
        if r['two'] is not None and r['sides'] == (True, True): return r['two'], 'trusted'
        if r.get('far') is not None and r['sides'] != (True, True): return r['far'], 'far'
        return None, None
    for L in seq.values():
        L.sort(key=lambda r: r['time'])
        for a, b in zip(L, L[1:]):
            if a['facing'] != b['facing'] or 'nudged' in a['action']: continue
            between = [m for m in moves[a['host']] if a['time'] < m['time'][:19] <= b['time']]
            if not between or any(m['kind'] != 'move' for m in between): continue
            (va, ka), (vb, kb) = val(a), val(b)
            side = any(float(m['nominal_deg'] or 0) % 180 != 0 for m in between)   # a belt or push carried it sideways
            if va is None or vb is None: continue
            if side: res[f'{ka} -> {kb} (sideways move)'].append(abs(vb - va)); continue
            n = min(sum(int(m['squares'] or 1) for m in between), 3)
            res[f'{ka} -> {kb}, {n}{"+" if n == 3 else ""} squares'].append(abs(vb - va))
            if ka == 'far' and a['t']['trusted'] == '1':   # same pairs measured from the detector's own reading
                res['far -> any, the two-seam reading instead'].append(abs(vb - float(a['t']['side_mm'])))
                res['far -> any, the far reading (same pairs)'].append(abs(vb - va))
    print('\nNext picture |change| (same robot and facing, only drives between, by squares driven forward/back):')
    for k, v in sorted(res.items()):
        print('  %-36s n %3d  median %.1f  p90 %.1f  max %.1f' % (k, len(v), st.median(v), pct(v, .9), max(v)))

    if '--draw' in sys.argv:
        n = int(sys.argv[sys.argv.index('--draw') + 1])
        out = '/tmp/claude-1000/s/402227987693/scratchpad/across_draw'
        os.makedirs(out, exist_ok=True)
        random.seed(4)
        cand = [r for r in G if r['far'] is not None]
        for r in random.sample(cand, min(n, len(cand))): draw(r, out)
        print(f'\nDrew {n} frames to {out}')
    return P


def draw(r, out):
    """The two column seams the far reading puts the robot between (green), and the rows it used (blue)."""
    t = r['t']; vx = (float(t['vx0']) + float(t['vx1'])); vy = (float(t['vy0']) + float(t['vy1']))   # full res
    im = Image.open(PHASE + r['frame']).convert('RGB'); dr = ImageDraw.Draw(im)
    for s in (-B.HALF - r['far'], B.HALF - r['far']):
        dr.line([(vx, vy), (vx + s / H * (480 - vy), 480)], fill=(0, 255, 0), width=2)
    for z in (BEYOND_NEAR, BEYOND_FAR):
        y = vy + 2 * B.FOCAL_HALF * H / z; dr.line([(0, y), (639, y)], fill=(0, 120, 255), width=1)
    dr.text((5, 5), '%s far %+.1f (%s) two %s' % (r['frame'][:28], r['far'], r['how'], t['side_mm'] if t['trusted'] == '1' else '-'), fill=(255, 255, 0))
    im.save(os.path.join(out, r['frame'].replace('.jpg', '_far.jpg')))


if __name__ == '__main__':
    main()
