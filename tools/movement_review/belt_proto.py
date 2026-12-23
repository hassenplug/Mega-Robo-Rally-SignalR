"""Belt prototype (BOARD_AWARE_ALIGNMENT_DESIGN.md, "Belt prototype", 2026-12-20).

A straight belt's print (rollers, black band, arrow shaft) puts lines through the vanishing point about 15 mm
apart, so the column seams can't be told from print lines by position (one_seam.py: 57% of pictures face a belt).
What differs is beside them. A seam is a thin dark line with the tiles' light margins on both sides (a belt's side
edges are light grey from 1.8 to 9.1 mm in from the seam, element10_top.png); a print line has the green rollers
or the black band on at least one side. So: sample the frame's brightness MARGIN_MM either side of each line,
over the rows of the square ahead, keep the lines that are light on both sides, and read sideways from them with
the camera height fixed (one_seam.py).

Guard: every belt tile has its black band through the middle, so the middle of the column the reading puts the
robot in must be dark (below CENTRE_DARK). When it is light the camera is looking down a plain column: the robot
is more than half a square out, or not where the game thinks, and the seams it read belong to the wrong column.

Independent check (not used for the reading): for straight belts running along the robot's view, fit the belt
art's brightness profile across the column (element10/20_top.png) to the frame's brightness along lines through
the vanishing point, and compare the column centre it finds with the seam reading.

Usage: python3 -I belt_proto.py ONESEAM_CSV [--draw N]
  --draw N: save N belt frames with the chosen seams drawn, to the scratch folder printed at the end.
"""
import math, os, random, re, statistics as st, sys
from collections import defaultdict
import numpy as np
from PIL import Image, ImageDraw
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))   # python3 -I leaves the script's folder out
from one_seam import load, inliers, both, pct, stats, size, MOVE_LOG, SQ, HALF, COLMIN, TOL_H, csv

MARGIN_MM = 4.5          # middle of a belt's light margin (1.8-9.1 mm from the seam)
Z_NEAR, Z_FAR = 50, 100  # the square ahead: the camera sees nothing nearer than ~48 mm; its far seam is ~104 mm
LIGHT = 0.75             # a side is light if its mean is at least this share of the floor's light level
REF_PCT = 0.95           # the floor's light level: this percentile of the band of rows
FOCAL_HALF = 204         # SeamDetector.FocalPx at the 320x240 half frame
TOP = 79                 # SeamDetector.Top: the floor is searched from this row down
OWN_MAX = SQ / 46.2      # |slope| of a seam of the robot's own column is below this (its |X| < 76.2 mm)
CENTRE_MM = 15           # the guard looks at the middle +-15 mm of the column (black band and arrow)
CENTRE_DARK = 0.75       # 7 games: belt columns median 0.38, p99 0.79; plain columns median 0.94, p5 0.87
FIT_MIN = 0.7            # the profile fit is believed from this correlation up
PHASE = '/home/mrr/images/phase/'
ART = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'MRR.Config', 'wwwroot', 'images',
                   'element%d_top.png')

_img = {}


def half_luma(frame):
    if frame not in _img:
        _img.clear()
        _img[frame] = Image.open(PHASE + frame).convert('L').resize((320, 240), Image.BOX)
    return _img[frame]


def classify(im, vx, vy, slopes, h):
    """For each slope: 'seam' (light both sides), 'half' (one side off the frame, the other light) or 'not'."""
    rows = [y for y in range(max(TOP, int(vy + FOCAL_HALF * h / Z_FAR)), min(239, int(vy + FOCAL_HALF * h / Z_NEAR)) + 1)]
    if len(rows) < 8: return {b: 'not' for b in slopes}, None
    px = im.load()
    band = sorted(px[x, y] for y in rows for x in range(0, 320, 2))
    ref = band[int(REF_PCT * (len(band) - 1))]
    d = MARGIN_MM / h

    def side(b):
        v = [px[int(round(vx + b * (y - vy))), y] for y in rows if 0 <= vx + b * (y - vy) <= 319]
        return st.mean(v) if len(v) >= len(rows) // 2 else None
    out = {}
    for b in slopes:
        L, R = side(b - d), side(b + d)
        known = [x for x in (L, R) if x is not None]
        if not known or any(x < LIGHT * ref for x in known): out[b] = 'not'
        else: out[b] = 'seam' if len(known) == 2 else 'half'
    return out, ref


def reading(im, vx, vy, inl, h):
    """(sideways mm, method) from the lines light on both sides, or (None, why)."""
    own = [(b, v) for b, v in inl if COLMIN < abs(b) < OWN_MAX]
    cls, ref = classify(im, vx, vy, [b for b, _ in own], h)
    lefts = [(b, v, cls[b]) for b, v in own if b < 0 and cls[b] != 'not']
    rights = [(b, v, cls[b]) for b, v in own if b > 0 and cls[b] != 'not']
    pairs = [((cl == 'seam') + (cr == 'seam'), vl + vr, l, r) for l, vl, cl in lefts for r, vr, cr in rights
             if 'seam' in (cl, cr) and abs(SQ / (r - l) - h) <= TOL_H]
    if pairs:
        _, _, l, r = max(pairs)
        return -h * (l + r) / 2, 'pair'
    sl = [x for x in lefts if x[2] == 'seam']; sr = [x for x in rights if x[2] == 'seam']
    if sl and sr: return None, 'seams that are not a square apart'
    if sl:
        b = max(sl, key=lambda x: x[1])[0]; return -HALF - h * b, 'left seam'
    if sr:
        b = max(sr, key=lambda x: x[1])[0]; return HALF - h * b, 'right seam'
    return None, 'no seam light on both sides'


def frame_reading(r):
    """(sideways mm, method) or (None, why). On a belt frame the column's middle must be dark (the guard)."""
    t = r['t']
    if not t['vx0'] or not t['vx1']: return None, 'no vanishing point'
    im = half_luma(r['frame'])
    s0, m0 = reading(im, float(t['vx0']), float(t['vy0']), inliers(t['lines0']), r['h'])
    s1, m1 = reading(im, float(t['vx1']), float(t['vy1']), inliers(t['lines1']), r['h'])
    v = both(s0, s1)
    if v is None: return None, m0 if s0 is None else m1 if s1 is None else 'samplings disagree'
    r['centre'] = centre_share(r, v)
    if is_belt(ahead_type(r)) and r['centre'] is not None and r['centre'] >= CENTRE_DARK:
        r['guarded'] = v
        return None, 'column middle is light (not the belt the board shows)'
    return v, m0 if m0 == m1 else 'pair' if 'pair' in (m0, m1) else m0


def _rows_vp(r):
    t = r['t']; h = r['h']
    vx = (float(t['vx0']) + float(t['vx1'])) / 2; vy = (float(t['vy0']) + float(t['vy1'])) / 2
    ys = np.arange(max(TOP, int(vy + FOCAL_HALF * h / Z_FAR)), min(239, int(vy + FOCAL_HALF * h / Z_NEAR)) + 1)
    return vx, vy, ys


def _along(A, vx, vy, ys, S, h):
    """Mean brightness along the line through the vanishing point at each sideways offset S (mm from the camera),
    over rows ys; NaN where fewer than half the rows are in the frame."""
    X = np.rint(vx + (S[:, None] / h) * (ys[None, :] - vy)).astype(int)
    ok = (X >= 0) & (X <= 319)
    V = np.where(ok, A[np.broadcast_to(ys, X.shape), np.clip(X, 0, 319)], 0.0)
    n = ok.sum(axis=1)
    return np.where(n >= len(ys) // 2, V.sum(axis=1) / np.maximum(n, 1), np.nan)


def centre_share(r, side):
    """Mean brightness of the middle +-CENTRE_MM of the column the reading puts the robot in, as a share of the
    floor's light level (as in classify), or None when too little of it is in the frame."""
    vx, vy, ys = _rows_vp(r)
    if len(ys) < 8: return None
    A = np.asarray(half_luma(r['frame']), dtype=float)
    band = np.sort(A[ys][:, ::2].ravel()); ref = band[int(REF_PCT * (len(band) - 1))]
    L = _along(A, vx, vy, ys, -side + np.arange(-CENTRE_MM, CENTRE_MM + 0.01, 1.5), r['h'])
    return None if np.isnan(L).mean() > 0.5 else float(np.nanmean(L)) / ref


# Independent check: the belt art's brightness profile across the column, fitted to the frame.
STEP = 0.5
U = np.arange(-38.0, 38.0 + STEP / 2, STEP)        # across the column, mm from its centre
S_OBS = np.arange(-90.0, 90.0 + STEP / 2, STEP)    # across the frame, mm from the camera
_tpl = {}


def template(kind):
    if kind not in _tpl:
        a = np.asarray(Image.open(ART % kind).convert('L'), dtype=float).mean(axis=0)   # the art's belt runs up/down
        _tpl[kind] = np.interp(U, (np.arange(len(a)) + 0.5) * SQ / len(a) - HALF, a)
    return _tpl[kind]


def straight_along(r):
    """10 or 20 when the square ahead is a straight belt running along the robot's view, else None."""
    if r['sq_ahead'] in ('', 'off'): return None
    kind, rot = map(int, r['sq_ahead'].split(':')[:2]); steps = 0 if rot == 0 else rot - 1
    if kind not in (10, 20): return None
    return kind if (steps % 2 == 0) == (r['facing'] in ('Up', 'Down')) else None


def profile_fit(r, cmax=45.0):
    """(sideways mm, correlation) of the best fit of the belt art's profile, or None."""
    kind = straight_along(r)
    if kind is None or not r['t']['vx0'] or not r['t']['vx1']: return None
    vx, vy, ys = _rows_vp(r)
    if len(ys) < 8: return None
    L = _along(np.asarray(half_luma(r['frame']), dtype=float), vx, vy, ys, S_OBS, r['h'])
    tpl = template(kind); best = None
    for c in np.arange(-cmax, cmax + STEP / 2, STEP):
        v = L[np.rint((c + U - S_OBS[0]) / STEP).astype(int)]; m = ~np.isnan(v)
        if m.mean() < 0.7: continue
        a = v[m] - v[m].mean(); b = tpl[m] - tpl[m].mean(); d = math.sqrt((a * a).sum() * (b * b).sum())
        if d and (best is None or (a * b).sum() / d > best[1]): best = (-float(c), float((a * b).sum() / d))
    return best


def ahead_type(r):
    return int(r['sq_ahead'].split(':')[0]) if r['sq_ahead'] not in ('', 'off') else -1


def is_belt(t): return 10 <= t < 30 or 56 <= t <= 58


def main():
    P, _ = load(sys.argv[1])
    for r in P:
        r['new'], r['how'] = frame_reading(r)
        r['fit'] = profile_fit(r)
    F = [r for r in P if not r['check'] and r['sides'] is not None]

    # 1. Sanity: trusted frames with a plain square ahead, both side seams readable.
    V = [r for r in F if r['two'] is not None and r['sides'] == (True, True) and ahead_type(r) in (0, 200)]
    print(f'Plain square ahead, trusted ({len(V)}): new reading against the two-seam reading')
    print('  ' + stats([r['new'] - r['two'] for r in V if r['new'] is not None]) + '   no reading %d' % sum(r['new'] is None for r in V))
    print('  by method: ' + ', '.join(f'{k} {v}' for k, v in sorted(_count(r['how'] for r in V).items(), key=lambda kv: -kv[1])))

    # 2. Belt squares ahead.
    print('\nBelt square ahead (end-of-phase frames):')
    for lab, sel in (('both side seams readable (belt along the robot)', lambda r: r['sides'] == (True, True)),
                     ('one side readable', lambda r: sum(r['sides']) == 1),
                     ('no side readable', lambda r: not any(r['sides']))):
        B = [r for r in F if is_belt(ahead_type(r)) and sel(r)]
        got = [r for r in B if r['new'] is not None]
        print(f'  {lab}: {len(B)} frames, reading on {len(got)}: |side| ' + size([r['new'] for r in got]))
        print('    by method: ' + ', '.join(f'{k} {v}' for k, v in sorted(_count(r['how'] for r in B).items(), key=lambda kv: -kv[1])))
    tb = [r for r in F if is_belt(ahead_type(r)) and r['two'] is not None]
    print(f'  the detector trusted {len(tb)} of them (the board check then stopped it acting): new - two-seam ' +
          stats([r['new'] - r['two'] for r in tb if r['new'] is not None]) + ', no new reading %d' % sum(r['new'] is None for r in tb))
    g = [r for r in P if 'guarded' in r and is_belt(ahead_type(r))]
    print(f'  guard: {len(g)} belt frames read a column whose middle is light; their readings were |side| ' +
          size([r['guarded'] for r in g]))

    # 2b. Independent check: the belt print's profile, straight belts along the view.
    fitted = [r for r in P if r['fit'] is not None]
    good = [r for r in fitted if r['fit'][1] >= FIT_MIN]
    print(f'\nProfile fit, straight belt along the view ({len(fitted)} frames, correlation >= {FIT_MIN} on {len(good)}):')
    for lab, sel in (('all methods', lambda r: True), ('pair', lambda r: r['how'] == 'pair'),
                     ('left or right seam', lambda r: r['how'] in ('left seam', 'right seam'))):
        d = [r['new'] - r['fit'][0] for r in good if r['new'] is not None and sel(r)]
        print('  new - fit, %-19s ' % lab + stats(d))
    print('  correlation below %.1f: %d frames; with a reading, new - fit ' % (FIT_MIN, len(fitted) - len(good)) +
          stats([r['new'] - r['fit'][0] for r in fitted if r['fit'][1] < FIT_MIN and r['new'] is not None]))
    print('  fitted but no seam reading: %d' % sum(r['new'] is None for r in good))

    # 3. Next picture: same robot, same facing, only drives between, the first not nudged.
    moves = defaultdict(list)
    for m in csv.DictReader(open(MOVE_LOG)): moves[m['host']].append(m)
    seq = defaultdict(list)
    for r in F: seq[r['host']].append(r)
    res = defaultdict(list); by_fit = ([], [])
    for L in seq.values():
        L.sort(key=lambda r: r['time'])
        for a, b in zip(L, L[1:]):
            if a['facing'] != b['facing'] or 'nudged' in a['action']: continue
            between = [m for m in moves[a['host']] if a['time'] < m['time'][:19] <= b['time']]
            if not between or any(m['kind'] != 'move' for m in between): continue
            def val(r):
                if r['two'] is not None and r['sides'] == (True, True): return r['two'], 'trusted'
                if r['new'] is not None and is_belt(ahead_type(r)): return r['new'], 'belt'
                return None, None
            (va, ka), (vb, kb) = val(a), val(b)
            if va is not None and vb is not None: res[f'{ka} -> {kb}'].append(abs(vb - va))
            if ka == kb == 'belt' and all(r['fit'] and r['fit'][1] >= FIT_MIN for r in (a, b)):
                by_fit[0].append(abs(vb - va)); by_fit[1].append(abs(b['fit'][0] - a['fit'][0]))
    print('\nNext picture |change| (same robot and facing, only drives between):')
    for k, v in sorted(res.items()):
        print('  %-20s n %3d  median %.1f  p90 %.1f  max %.1f' % (k, len(v), st.median(v), pct(v, .9), max(v)))
    if by_fit[0]:
        print('  belt -> belt, both fitted: seam reading median %.1f p90 %.1f; profile fit median %.1f p90 %.1f (n %d)'
              % (st.median(by_fit[0]), pct(by_fit[0], .9), st.median(by_fit[1]), pct(by_fit[1], .9), len(by_fit[0])))

    # 4. Nudge checks (plan trusted): the check should read plan sideways + nudge asked.
    plans = defaultdict(list)
    for r in P:
        if not r['check']: plans[(r['host'], r['turn'], r['phase'])].append(r)
    from datetime import datetime
    e_two, e_new, e_new_rej = [], [], []
    for c in (r for r in P if r['check']):
        ct = datetime.fromisoformat(c['time'])
        p = max((p for p in plans[(c['host'], c['turn'], c['phase'])]
                 if 0 <= (ct - datetime.fromisoformat(p['time'])).total_seconds() <= 30), key=lambda p: p['time'], default=None)
        if not p or p['two'] is None: continue
        m = re.search(r'nudged sideways ([-+]\d+)', p['action']); x = p['two'] + (float(m.group(1)) if m else 0.0)
        if c['two'] is not None: e_two.append(c['two'] - x)
        if c['new'] is not None: (e_new if c['two'] is not None else e_new_rej).append(c['new'] - x)
    print('\nNudge checks: check reading against plan sideways + nudge asked')
    print('  two-seam, check trusted      ' + stats(e_two))
    print('  new, check trusted           ' + stats(e_new))
    print('  new, check NOT trusted       ' + stats(e_new_rej))

    # 5. Pictures to look at.
    if '--draw' in sys.argv:
        n = int(sys.argv[sys.argv.index('--draw') + 1])
        out = '/tmp/claude-1000/s/402227987693/scratchpad/belt_draw'
        os.makedirs(out, exist_ok=True)
        random.seed(2)
        pick = random.sample([r for r in F if is_belt(ahead_type(r)) and r['sides'] == (True, True) and r['new'] is not None], n)
        for r in pick: draw(r, out)
        print(f'\nDrew {n} frames to {out}')


def draw(r, out):
    """The frame with the lines through the vanishing point: green = seam (light both sides), red = not."""
    t = r['t']; vx, vy = 2 * float(t['vx0']), 2 * float(t['vy0'])
    im = Image.open(PHASE + r['frame']).convert('RGB'); dr = ImageDraw.Draw(im)
    inl = [(b, v) for b, v in inliers(t['lines0']) if COLMIN < abs(b) < OWN_MAX]
    cls, _ = classify(half_luma(r['frame']), float(t['vx0']), float(t['vy0']), [b for b, _ in inl], r['h'])
    for b, _ in inl:
        dr.line([(vx, vy), (vx + b * (480 - vy), 480)], fill=(0, 255, 0) if cls[b] == 'seam' else (255, 200, 0) if cls[b] == 'half' else (255, 0, 0), width=2)
    dr.text((5, 5), '%s new %+.1f (%s)' % (r['frame'][:24], r['new'], r['how']), fill=(255, 255, 0))
    im.save(os.path.join(out, r['frame'].replace('.jpg', '_belt.jpg')))


def _count(it):
    c = defaultdict(int)
    for x in it: c[x] += 1
    return c


if __name__ == '__main__':
    main()
