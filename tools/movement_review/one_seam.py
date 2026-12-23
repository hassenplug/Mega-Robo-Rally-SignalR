"""One-seam test (BOARD_AWARE_ALIGNMENT_DESIGN.md, "One-seam test", 2026-12-20).

Sideways from the column seams with the camera height fixed at the robot's median (46 mm on every robot),
instead of the height the two seams imply:
  one seam : right seam slope r = (38.1 - side)/h, left seam slope l = -(38.1 + side)/h  (SeamAnalysis.SideMm)
  pair     : of the lines through the vanishing point, the left/right pair whose spacing implies h within
             TOL_H mm (the detector takes the lines nearest the middle, so print inside the column wins)
Scored against the detector's two-seam reading on trusted frames, and against nudge checks.

Usage: python3 -I one_seam.py ONESEAM_CSV [PHASE_LOG]
  ONESEAM_CSV: from oneseam/ (frame paths on stdin, see the README); PHASE_LOG default: every
  /home/mrr/images/phase/phase-log*.csv with the board position (frames since 2026-12-12). The game starts a
  new phase-log.csv, keeping the old one as phase-log-until-*.csv, whenever its columns change.
"""
import csv, glob, re, sys, statistics as st
from collections import defaultdict
from datetime import datetime

SQ, HALF = 76.2, 38.1
COLMIN = 0.2      # SeamDetector.ColumnSlopeMin: flatter lines are not the column's
TOL_H = 3.0       # pair: implied camera height within this of the robot's (sd of trusted readings 1.2 mm)
SELF = 2.5        # SeamDetector.MaxSelfCheckSideMm: the two samplings must agree this closely
MIN_H_FRAMES = 15
MOVE_LOG = '/home/mrr/images/phase/move-log.csv'
PHASE_LOGS = '/home/mrr/images/phase/phase-log*.csv'

# BoardSeams.LightEdges by SquareType number (top, right, bottom, left as drawn; '.' = dark). Walls (200):
# its bar is the wall, which no longer blocks a side seam, so all its edges count as light here.
LIGHT = {0: 'TRBL', 10: '.R.L', 11: '..BL', 12: '.RB.', 13: '.R..', 14: '...L', 15: '..B.', 16: '....',
         20: '.R.L', 21: '..BL', 22: '.RB.', 23: '.R..', 24: '...L', 25: '..B.', 26: '....', 31: 'TRBL',
         32: 'TRBL', 40: '....', 55: 'TRBL', 56: '.R.L', 57: '..BL', 58: '.RB.', 100: 'TRBL', 110: 'TRBL',
         120: 'TRBL', 200: 'TRBL'}
DIRS = {'Up': 1, 'Right': 2, 'Down': 3, 'Left': 4}


def turn(d, k): return (d - 1 + k + 8) % 4 + 1


def light(code, side):
    """BoardSeams.IsLight for a logged "type:rotation" square; None past the board edge."""
    if code in ('', 'off'): return None
    t, rot = (int(x) for x in code.split(':'))
    edges = LIGHT.get(t)
    if edges is None: return False
    steps = 0 if rot == 0 else rot - 1
    return edges[((side - 1) - steps + 8) % 4] != '.'


def side_seams(r):
    """(left readable, right readable) as BoardSeams.Look judges the side seams; None without a board view."""
    f = DIRS.get(r.get('facing', ''))
    if f is None or not r.get('sq_ahead'): return None
    if r['sq_ahead'] == 'off': return (False, False)
    out = []
    for k, nb in ((-1, 'sq_ahead_left'), (1, 'sq_ahead_right')):
        s = turn(f, k)
        b = light(r[nb], turn(s, 2))
        out.append(bool(light(r['sq_ahead'], s)) and b is not False)
    return tuple(out)


def num(s): return float(s) if s not in ('', None) else None
def pct(v, p): v = sorted(v); return v[min(len(v) - 1, int(p * len(v)))] if v else float('nan')
def host_of(frame): return re.search(r'AIM-[0-9A-F]+', frame).group(0)


def inliers(field):
    out = []
    for part in field.split(';') if field else []:
        b, a, v, i = part.split(':')
        if i == '1': out.append((float(b), int(v)))
    return out


def one_seam(inl, h):
    """(left-seam side, right-seam side) from the lines the detector would take, h fixed."""
    l = max((b for b, _ in inl if b < -COLMIN), default=None)
    r = min((b for b, _ in inl if b > COLMIN), default=None)
    return (None if l is None else -HALF - h * l, None if r is None else HALF - h * r, l, r)


def pair(inl, h):
    """Best left/right pair one square apart at height h: (side, l, r, candidates)."""
    cands = [(vl + vr, l, r) for l, vl in inl if l < -COLMIN for r, vr in inl if r > COLMIN
             if abs(SQ / (r - l) - h) <= TOL_H]
    if not cands: return (None, None, None, 0)
    _, l, r = max(cands)
    return (-h * (l + r) / 2, l, r, len(cands))


def both(a, b):
    """Mean of the two samplings if both read and agree within SELF; else None."""
    if a is None or b is None or abs(a - b) > SELF: return None
    return (a + b) / 2


def stats(errs):
    e = [abs(x) for x in errs]
    if not e: return 'n 0'
    return 'n %4d  median %.2f  p90 %.2f  max %5.1f  within 2 mm %3.0f%%' % (
        len(e), st.median(e), pct(e, .9), max(e), 100 * sum(x <= 2 for x in e) / len(e))


def load(oneseam_csv, phase_log=None):
    """Phase-log rows that have a frame in oneseam_csv, with: t (the oneseam row), host, day, sides (board),
    check, h (fixed camera height), L/R (one seam), pair, two (two-seam reading if trusted). Also returns
    the camera heights by (host, day). phase_log: one log file; default every one with the board columns."""
    T = {r['file']: r for r in csv.DictReader(open(oneseam_csv)) if r.get('trusted') in ('0', '1')}
    files = [phase_log] if phase_log else sorted(glob.glob(PHASE_LOGS))
    P = [r for f in files for r in csv.DictReader(open(f)) if 'sq_ahead' in r and r['frame'] in T]
    for r in P:
        r['t'] = T[r['frame']]; r['host'] = host_of(r['frame']); r['day'] = r['time'][:10]
        r['sides'] = side_seams(r)
        r['check'] = r['frame'].endswith('_check.jpg')

    # Camera height per robot: median of trusted frames with both side seams readable, other days only.
    H = defaultdict(list)
    for r in P:
        if r['t']['trusted'] == '1' and r['sides'] == (True, True): H[(r['host'], r['day'])].append(float(r['t']['height_mm']))
    days = sorted({d for _, d in H})

    def h_fixed(host, day):
        v = sum((H.get((host, d), []) for d in days if d != day), [])
        if len(v) >= MIN_H_FRAMES: return st.median(v)
        v = sum((x for (hh, d), x in H.items() if d != day), [])        # other days, every robot
        return st.median(v) if v else 46.0

    for r in P:
        t = r['t']; h = h_fixed(r['host'], r['day']); r['h'] = h
        i0, i1 = inliers(t['lines0']), inliers(t['lines1'])
        o0, o1 = one_seam(i0, h), one_seam(i1, h)
        p0, p1 = pair(i0, h), pair(i1, h)
        r['L'] = both(o0[0], o1[0]); r['R'] = both(o0[1], o1[1])
        r['pair'] = both(p0[0], p1[0])
        r['pair_is_detectors'] = p0[1] == o0[2] and p0[2] == o0[3]
        r['pair_cands'] = max(p0[3], p1[3])
        r['two'] = num(t['side_mm']) if t['trusted'] == '1' else None
    return P, H


def main():
    P, H = load(sys.argv[1], *sys.argv[2:3])

    # 1. The board port agrees with the board check the game logged (only since the 12-19 wall change).
    new = [r for r in P if r['time'] >= '2026-12-20 18:52' and r['sides'] is not None]
    agree = sum((all(r['sides'])) == (not r['board_check'].startswith('side seams unreadable')) for r in new)
    print(f'Board port vs logged board check (12-20 evening): {agree}/{len(new)} agree')

    # 2. Camera height per robot (load: median of the other days, used as the fixed height).
    days = sorted({d for _, d in H}); hosts = sorted({h for h, _ in H})
    print('\nCamera height (trusted, both sides readable): median per day, sd')
    for host in hosts:
        print('  %s ' % host + '  '.join('%s %4s' % (d[5:], ('%.1f' % st.median(H[(host, d)])) if H.get((host, d)) else '-') for d in days)
              + '   sd %.2f' % st.pstdev(sum((H.get((host, d), []) for d in days), [])))

    # 3. Validation: trusted frames, both side seams readable (the readings the game acts on now).
    V = [r for r in P if r['two'] is not None and r['sides'] == (True, True)]
    print(f'\nValidation on {len(V)} trusted frames with both side seams readable (against the two-seam reading):')
    for name, key in (('left seam alone ', 'L'), ('right seam alone', 'R'), ('pair, fixed h   ', 'pair')):
        print(f'  {name}  ' + stats([r[key] - r['two'] for r in V if r[key] is not None])
              + f'   no reading {sum(r[key] is None for r in V)}')
    print('  pair = the detector\'s pair on %d of %d' % (sum(r['pair_is_detectors'] for r in V), len(V)))
    print('  per robot, p90 left / right seam alone:')
    for host in hosts:
        sel = [r for r in V if r['host'] == host]
        if sel: print('    %s n %3d  %.2f / %.2f   h %.1f' % (host, len(sel),
                      pct([abs(r['L'] - r['two']) for r in sel if r['L'] is not None], .9),
                      pct([abs(r['R'] - r['two']) for r in sel if r['R'] is not None], .9), sel[0]['h']))

    # 4. What it adds, on the end-of-phase frames (not checks).
    print('\nEnd-of-phase frames by what the board allows and the detector verdict; readings each method adds:')
    F = [r for r in P if not r['check'] and r['sides'] is not None]
    groups = defaultdict(list)
    for r in F:
        s = r['sides']
        b = 'both sides readable' if s == (True, True) else 'one side readable' if any(s) else 'no side readable'
        v = re.sub(r'camera height .*', 'camera height out of range', r['t']['verdict'])
        v = re.sub(r'unstable.*', 'unstable', v)
        groups[(b, v)].append(r)
    print('  %-20s %-28s %5s %7s %7s %7s' % ('board', 'verdict', 'n', 'pair', 'L only', 'R only'))
    for (b, v), sel in sorted(groups.items(), key=lambda kv: (kv[0][0], -len(kv[1]))):
        okL = [r for r in sel if r['sides'][0] and r['L'] is not None]
        okR = [r for r in sel if r['sides'][1] and r['R'] is not None]
        print('  %-20s %-28s %5d %7d %7d %7d' % (b, v, len(sel), sum(r['pair'] is not None for r in sel), len(okL), len(okR)))
    one = [r for r in F if r['two'] is not None and r['sides'] in ((True, False), (False, True))]
    e = [(r['L'] if r['sides'][0] else r['R']) - r['two'] for r in one if (r['L'] if r['sides'][0] else r['R']) is not None]
    print(f'  trusted, one side readable: the readable seam alone against the two-seam reading: ' + stats(e))

    # 5. Nudge checks: the check frame should read the plan frame's sideways plus the sideways nudge asked.
    # Two games can share a day and turn numbers: take the robot's plan frame from just before the check.
    plans = defaultdict(list)
    for r in P:
        if not r['check']: plans[(r['host'], r['turn'], r['phase'])].append(r)
    rows = []
    for c in (r for r in P if r['check']):
        ct = datetime.fromisoformat(c['time'])
        before = [p for p in plans[(c['host'], c['turn'], c['phase'])]
                  if 0 <= (ct - datetime.fromisoformat(p['time'])).total_seconds() <= 30]
        p = max(before, key=lambda p: p['time'], default=None)
        if not p or p['two'] is None: continue
        m = re.search(r'nudged sideways ([-+]\d+)', p['action'])
        rows.append((c, p['two'] + (float(m.group(1)) if m else 0.0)))
    print(f'\nNudge checks ({len(rows)} with a trusted plan frame): check reading against plan sideways + nudge asked')
    print('  two-seam, check trusted        ' + stats([c['two'] - x for c, x in rows if c['two'] is not None]))
    print('  pair, check trusted            ' + stats([c['pair'] - x for c, x in rows if c['two'] is not None and c['pair'] is not None]))
    print('  pair, check NOT trusted        ' + stats([c['pair'] - x for c, x in rows if c['two'] is None and c['pair'] is not None])
          + f'   (of {sum(c["two"] is None for c, _ in rows)} not trusted)')
    for side, key in ((0, 'L'), (1, 'R')):
        print(f'  {key} seam alone, check NOT trusted ' + stats([c[key] - x for c, x in rows if c['two'] is None and c[key] is not None]))
    one_rej = [r for r in F if r['two'] is None and r['sides'] in ((True, False), (False, True))]
    print('  readable seam alone, one side readable, not trusted: |side| ' + size([r['L'] if r['sides'][0] else r['R'] for r in one_rej
                                                                               if (r['L'] if r['sides'][0] else r['R']) is not None]))

    # 6. The pair rescue by the square ahead (both side seams readable, detector not trusted). Checked three
    # ways: the size of the readings (trusted ones: median ~3.5 mm), the robot's next picture (same facing,
    # only drives between, the first not acted on: it should read about the same), and the nudge checks.
    moves = defaultdict(list)
    for m in csv.DictReader(open(MOVE_LOG)): moves[m['host']].append(m)
    seq = defaultdict(list)
    for r in F: seq[r['host']].append(r)
    for L in seq.values(): L.sort(key=lambda r: r['time'])
    print('\nPair rescue by the square ahead (both side seams readable):')
    print('  %-18s %7s %8s %7s  %-42s %-30s %s' % ('square ahead', 'trusted', 'rejected', 'rescued', 'rescued |side|',
                                                  'next picture |change| (n)', 'nudge checks'))
    for g in ('plain', 'flag/start/reboot', 'gear', 'belt', 'other'):
        def ok(r, g=g): return r['sides'] == (True, True) and ahead_group(r) == g
        def val(r): return r['two'] if r['two'] is not None else r['pair']
        trusted = [r for r in F if ok(r) and r['two'] is not None]
        rej = [r for r in F if ok(r) and r['two'] is None]
        resc = [r for r in rej if r['pair'] is not None]
        change = []
        for L in seq.values():
            for a, b in zip(L, L[1:]):
                if a['facing'] != b['facing'] or a['sides'] != (True, True) or b['sides'] != (True, True): continue
                if a['two'] is not None and b['two'] is not None: continue          # at least one rescued,
                if any(x['two'] is None and not ok(x) for x in (a, b)): continue    # and the rescued ones in g
                if a['two'] is not None and 'nudged' in a['action']: continue      # acted on: start unknown
                between = [m for m in moves[a['host']] if a['time'] < m['time'][:19] <= b['time']]
                if not between or any(m['kind'] != 'move' for m in between): continue
                if val(a) is not None and val(b) is not None: change.append(abs(val(b) - val(a)))
        nudge = [c['pair'] - x for c, x in rows if c['two'] is None and c['pair'] is not None and ok(c)]
        print('  %-18s %7d %8d %7d  %-42s %-30s %s' % (g, len(trusted), len(rej), len(resc), size([r['pair'] for r in resc]),
              ('median %.1f p90 %.1f (%d)' % (st.median(change), pct(change, .9), len(change))) if change else '-',
              ('max %.1f mm (%d)' % (max(abs(x) for x in nudge), len(nudge))) if nudge else '-'))
    base = []
    for L in seq.values():
        for a, b in zip(L, L[1:]):
            if a['two'] is None or b['two'] is None or 'nudged' in a['action'] or a['facing'] != b['facing']: continue
            if a['sides'] != (True, True) or b['sides'] != (True, True): continue
            between = [m for m in moves[a['host']] if a['time'] < m['time'][:19] <= b['time']]
            if between and all(m['kind'] == 'move' for m in between): base.append(abs(b['two'] - a['two']))
    print('  (two trusted pictures in a row: next picture |change| median %.1f p90 %.1f (%d))' % (st.median(base), pct(base, .9), len(base)))


def ahead_group(r):
    t = int(r['sq_ahead'].split(':')[0]) if r['sq_ahead'] not in ('', 'off') else -1
    return ('plain' if t in (0, 200) else 'flag/start/reboot' if t in (100, 110, 120) else 'gear' if t in (31, 32)
            else 'belt' if 10 <= t < 30 or 56 <= t <= 58 else 'other')


def size(v):
    v = [abs(x) for x in v]
    if not v: return 'n 0'
    return 'n %3d median %.1f p90 %.1f over 15 mm %d' % (len(v), st.median(v), pct(v, .9), sum(x > 15 for x in v))


if __name__ == '__main__':
    main()
