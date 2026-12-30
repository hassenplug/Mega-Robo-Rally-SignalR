"""Tile check (BOARD_AWARE_ALIGNMENT_DESIGN.md, "Tile check", 2026-12-28): does the square ahead in each phase
picture look like the tile the game's board says is there?

The game never reads tiles from the picture: what is ahead comes from the board layout and the square the game
thinks the robot is on. This checks that offline. For each end-of-phase picture it warps the part of the square
ahead the camera sees (50-100 mm from the camera, +-28 mm across) to a top-down patch, using the detector's
vanishing point and the robot's sideways/forward reading, and scores it (normalised correlation, grayscale)
against every tile code on the board, each turned to the board's rotation and the robot's facing: the share of
samples where both agree on dark/light print (a plain tile is all light), and normalised correlation for comparison. The templates
are the photos of the real tiles (MRR.Config/wwwroot/images/real, averaged per type), or the catalog art where
there is no photo (merges). A wall square is scored as plain: its bar stands up and is not drawn on the floor.
A small window of sideways and forward offsets is searched for every candidate alike.

Reported: how often the board's tile scores best, by kind; the dark share of the patch against this run's own
pictures of the same tile (the useful part: 2026-12-28 flagged 11 of 1,054, most of them robots far off within their
square); and the "neighbour test": does the tile of a square
next to the one the game expects (left, right, beyond, or the robot's own square) fit clearly better, as it
would if the robot were a square off?

Usage: python3 -I tile_check.py ONESEAM_CSV FROM TO [--draw N]   (FROM/TO 'YYYY-MM-DD HH:MM')
"""
import csv, glob, json, os, re, sys
from collections import Counter, defaultdict
import numpy as np
from PIL import Image, ImageDraw, ImageFilter

PHASE = '/home/mrr/images/phase/'
IMAGES = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', 'MRR.Config', 'wwwroot', 'images')
SQ, HALF = 76.2, 38.1
F = 408.0                   # SeamDetector.FocalPx at full resolution
H = 46.2                    # SeamDetector.BeltCameraHeightMm, when the frame gives none
XS = np.arange(-28, 28.1, 2.0)          # across, mm from the camera
ZS = np.arange(52, 98.1, 2.0)           # distance from the camera, mm
DIRS = {'Up': 1, 'Right': 2, 'Down': 3, 'Left': 4}
STEP = {1: (0, -1), 2: (1, 0), 3: (0, 1), 4: (-1, 0)}
LIGHT = {0: 'TRBL', 10: '.R.L', 11: '..BL', 12: '.RB.', 13: '.R..', 14: '...L', 15: '..B.', 16: '....',
         20: '.R.L', 21: '..BL', 22: '.RB.', 23: '.R..', 24: '...L', 25: '..B.', 26: '....', 31: 'TRBL',
         32: 'TRBL', 40: '....', 100: 'TRBL', 110: 'TRBL', 120: 'TRBL', 200: 'TRBL'}
MARGIN = 0.10               # the neighbour test (agreement share): a neighbour must beat the expected tile by this much
DARK = 0.5                  # dark print: under this share of the light level (picture: the floor's; template: its own)


def num(x):
    try: return float(x.replace('-+', '-'))
    except (ValueError, AttributeError): return None


def steps(rot): return 0 if rot == 0 else rot - 1


def template(t):
    """Upright grayscale template (64x64, as drawn: rotation Up) for a tile type: the mean of its real photos."""
    look = 0 if t == 200 else t
    fs = sorted(glob.glob(os.path.join(IMAGES, 'real', f'real{look}_*.png')) + glob.glob(os.path.join(IMAGES, 'real', f'real{look}-*_*.png')))
    if not fs:
        fs = sorted(glob.glob(os.path.join(IMAGES, f'element{look}_top.png')) + glob.glob(os.path.join(IMAGES, f'element{look}-*_top.png')))
    if not fs: return None
    a = [np.asarray(Image.open(f).convert('L').resize((64, 64), Image.BILINEAR), dtype=np.float32) for f in fs]
    return np.mean(a, axis=0)


def oriented(code, facing):
    """The tile's template in the robot's frame: row 0 = the edge farthest from the robot."""
    t, rot = (int(x) for x in code.split(':'))
    a = _tpl.setdefault(t, template(t))
    if a is None: return None
    a = np.rot90(a, k=-steps(rot))          # turned clockwise to the board's rotation (board Up at the top)
    return np.rot90(a, k=facing - 1)        # then the robot's facing to the top


_tpl = {}


def look_key(code, facing):
    """Codes that look the same from this facing (plain/wall, gears and pits ignore rotation)."""
    t, rot = (int(x) for x in code.split(':'))
    if t in (0, 200): return 'plain'
    if t in (31, 32, 40, 100, 110, 120): return str(t)
    return f'{t}:{(steps(rot) - (facing - 1)) % 4}'


def kind(code, facing):
    """plain, gear, pit, flag (flag/start/reboot), belt along, belt across, belt other, other; off."""
    if code in ('', 'off'): return 'off'
    t, rot = (int(x) for x in code.split(':'))
    if t in (0, 200): return 'plain'
    if t in (31, 32): return 'gear'
    if t == 40: return 'pit'
    if t in (100, 110, 120): return 'flag'
    if t in LIGHT and t not in (31, 32):
        e = LIGHT[t]; s = steps(rot)
        side = lambda d: e[((d - 1) - s) % 4] != '.'
        lr = side((facing - 2) % 4 + 1) and side(facing % 4 + 1)
        fb = side(facing) or side((facing + 1) % 4 + 1)
        if t in (10, 20): return 'belt along' if lr else 'belt across'
        return 'belt turn/merge'
    return 'other'


def luma(frame):
    """Full-resolution luma, 3x3 box blur against JPEG noise."""
    return np.asarray(Image.open(PHASE + frame).convert('L').filter(ImageFilter.BoxBlur(1)), dtype=np.float32)


def light_level(im, vy):
    """The floor's light level: the 95th percentile of the frame below the horizon (as SeamDetector's belt reading)."""
    return float(np.percentile(im[int(min(470, max(0, vy + 60))):, :], 95))


def observe(im, vx, vy, h):
    """The floor patch [z, X] sampled from the full-resolution frame (bilinear); None if it leaves the frame."""
    X, Z = np.meshgrid(XS, ZS)
    x = vx + F * X / Z; y = vy + F * h / Z
    if x.min() < 0 or x.max() > im.shape[1] - 2 or y.min() < 0 or y.max() > im.shape[0] - 2: return None
    x0 = np.floor(x).astype(int); y0 = np.floor(y).astype(int); fx = x - x0; fy = y - y0
    return (im[y0, x0] * (1 - fx) * (1 - fy) + im[y0, x0 + 1] * fx * (1 - fy)
            + im[y0 + 1, x0] * (1 - fx) * fy + im[y0 + 1, x0 + 1] * fx * fy)


def scores(obs, light, T, sides, fars):
    """For each template in T (n, 64, 64), best over the offsets of: the share of samples where picture and template
    agree on dark/light print (the main score; a plain tile is all light), and the normalised correlation."""
    od = (obs < DARK * light).ravel()
    o = obs.ravel() - obs.mean(); o /= np.linalg.norm(o) + 1e-9
    TD = T < DARK * np.percentile(T.reshape(len(T), -1), 95, axis=1)[:, None, None]
    X, Z = np.meshgrid(XS, ZS)
    agree = np.zeros(len(T)); corr = np.full(len(T), -1.0)
    for s in sides:
        for A in fars:
            u = X + s; v = A - Z                    # tile coordinates: across from the column centre, down from the far edge
            j = np.clip(((u + HALF) / SQ * 64).astype(int), 0, 63).ravel()
            i = np.clip((v / SQ * 64).astype(int), 0, 63).ravel()
            agree = np.maximum(agree, (TD[:, i, j] == od).mean(axis=1))
            E = T[:, i, j]; E = E - E.mean(axis=1, keepdims=True)
            corr = np.maximum(corr, (E @ o) / (np.linalg.norm(E, axis=1) + 1e-9))
    return agree, corr


def boards():
    out = defaultdict(list)
    for f in sorted(glob.glob(PHASE + 'board-*.json')):
        m = re.search(r'board-(\d+)-(\d{8})-(\d{6})\.json', f)
        t = f'{m[2][:4]}-{m[2][4:6]}-{m[2][6:]} {m[3][:2]}:{m[3][2:4]}:{m[3][4:]}'
        j = json.load(open(f))
        out[int(m[1])].append((t, {(s['x'], s['y']): f"{s['type']}:{s['rotation']}" for s in j['squares']}))
    return out


def main():
    src, t0, t1 = sys.argv[1], sys.argv[2], sys.argv[3]
    det = {os.path.basename(r['file']): r for r in csv.DictReader(open(src))}
    rows = []
    for f in sorted(glob.glob(PHASE + 'phase-log*.csv')):
        rd = csv.DictReader(open(f))
        if 'sq_ahead' not in (rd.fieldnames or []): continue
        rows += [r for r in rd if t0 <= r['time'] <= t1 and '_check' not in r['frame'] and r['frame'] in det]
    BD = boards()
    # Per robot: median vanishing point, for frames where the detector found none.
    vps = defaultdict(list)
    for r in rows:
        d = det[r['frame']]
        if d['vx'] and d['vy']: vps[r['host']].append((float(d['vx']), float(d['vy'])))
    med = {h: tuple(np.median(np.array(v), axis=0)) for h, v in vps.items()}
    res = []
    skipped = Counter()
    for n, r in enumerate(rows):
        if n % 200 == 0: print(f'{n}/{len(rows)}', file=sys.stderr)
        f = DIRS.get(r['facing'])
        if f is None or not r['x'] or r['sq_ahead'] in ('', 'off'): skipped['no position or off the board ahead'] += 1; continue
        if r['robot_ahead'] == '1': skipped['another robot ahead'] += 1; continue
        g = [b for t, b in BD.get(int(r['board_id']), []) if t <= r['time']]
        if not g: skipped['no board file'] += 1; continue
        grid = g[-1]
        d = det[r['frame']]
        trusted = d['trusted'] == '1'
        if d['vx'] and d['vy']: vx, vy = 640 * float(d['vx']), 480 * float(d['vy'])     # oneseam reports a share of the frame
        elif r['host'] in med: vx, vy = 640 * med[r['host']][0], 480 * med[r['host']][1]
        else: skipped['no vanishing point'] += 1; continue
        h = float(d['height_mm']) if trusted and d['height_mm'] else H
        side = num(d['side_mm']) if trusted else num(d.get('belt_side_mm', ''))
        ahead = num(d['ahead_mm']) if trusted else None
        sides = np.arange(side - 4, side + 4.1, 2) if side is not None else np.arange(-12, 12.1, 3)
        fars = np.arange(ahead - 4, ahead + 4.1, 2) if ahead is not None else np.arange(96, 112.1, 4)
        im = luma(r['frame'])
        obs = observe(im, vx, vy, h)
        if obs is None: skipped['patch leaves the frame'] += 1; continue
        light = light_level(im, vy)
        x, y = int(r['x']), int(r['y']); dx, dy = STEP[f]
        exp = r['sq_ahead']
        # Candidates: every code on the board, one per look.
        cand = {}
        for c in set(grid.values()) | {exp}:
            k = look_key(c, f)
            if k not in cand and oriented(c, f) is not None: cand[k] = c
        keys = list(cand)
        T = np.stack([oriented(cand[k], f) for k in keys])
        ag, co = scores(obs, light, T, sides, fars)
        sc = dict(zip(keys, ag)); cc = dict(zip(keys, co))
        ek = look_key(exp, f)
        if ek not in sc: skipped['no template for the expected tile'] += 1; continue
        best = max(sc, key=sc.get)
        # The neighbour test: the squares the picture would show if the robot were one square off.
        nb = {}
        for name, (px, py) in (('left', (x + dx + dy, y + dy - dx)), ('right', (x + dx - dy, y + dy + dx)),
                               ('beyond', (x + 2 * dx, y + 2 * dy)), ('own', (x, y))):
            c = grid.get((px, py), 'off')
            if c != 'off' and look_key(c, f) in sc and look_key(c, f) != ek: nb[name] = (c, sc[look_key(c, f)])
        cbest = max(cc, key=cc.get)
        res.append(dict(r=r, exp=exp, ek=ek, f=f, kind=kind(exp, f), score=sc[ek], best=cand[best], bscore=sc[best],
                        crank=1 + sum(v > cc[ek] for v in cc.values()), cbest=cand[cbest], dark=float((obs < DARK * light).mean()),
                        rank=1 + sum(v > sc[ek] for v in sc.values()), nb=nb, trusted=trusted,
                        vx=vx, vy=vy, h=h, side=side if side is not None else 0.0, ahead=ahead or 104.0))
    print(f'Pictures {len(rows)}, checked {len(res)}; skipped: ' + ', '.join(f'{k} {v}' for k, v in skipped.most_common()))
    print(f'Candidates per picture: the {len(set(look_key(c, 1) for c in BD[int(rows[0]["board_id"])][-1][1].values()))}-odd distinct looks on the board\n')
    print('By the kind of square the board says is ahead:')
    print('  main score: agreement on dark/light print; "corr": normalised correlation, for comparison')
    print('  %-16s %5s %7s %7s %8s %9s %10s %s' % ('kind', 'n', 'best', 'top 3', 'kind ok', 'score med', 'corr kind', 'best other kind when wrong'))
    for k in ('plain', 'gear', 'flag', 'pit', 'belt along', 'belt across', 'belt turn/merge', 'other'):
        R = [x for x in res if x['kind'] == k]
        if not R: continue
        ok = [x for x in R if kind(x['best'], x['f']) == k]
        wrong = Counter(kind(x['best'], x['f']) for x in R if kind(x['best'], x['f']) != k)
        print('  %-16s %5d %6.0f%% %6.0f%% %7.0f%% %9.2f %9.0f%% %s' % (k, len(R), 100 * sum(x['rank'] == 1 for x in R) / len(R),
              100 * sum(x['rank'] <= 3 for x in R) / len(R), 100 * len(ok) / len(R), np.median([x['score'] for x in R]),
              100 * sum(kind(x['cbest'], x['f']) == k for x in R) / len(R),
              ', '.join(f'{a} {b}' for a, b in wrong.most_common(3))))
    if not res: return res
    print('  %-16s %5d %6.0f%% %6.0f%% %7.0f%%' % ('all', len(res), 100 * sum(x['rank'] == 1 for x in res) / len(res),
          100 * sum(x['rank'] <= 3 for x in res) / len(res), 100 * sum(kind(x['best'], x['f']) == x['kind'] for x in res) / len(res)))
    # Dark share: how much of the patch is dark print, against the median of this run's pictures of the same tile
    # type seen the same way. The templates' own dark share is no guide (fast belts read 0.70 in the pictures, 0.32
    # in their photo); the game's own pictures are. Flag a light tile (plain, gear, flag) over 35% dark, or a dark
    # one (belt, pit) under 25% dark.
    grp = defaultdict(list)
    dkey = lambda x: ('plain' if x['exp'].split(':')[0] in ('0', '200') else x['exp'].split(':')[0]) + '/' + x['kind']
    for x in res: grp[dkey(x)].append(x['dark'])
    lightk = ('plain', 'gear', 'flag')
    dflag = [x for x in res if len(grp[dkey(x)]) >= 5 and ((x['kind'] in lightk and x['dark'] > 0.35) or (x['kind'] not in lightk and x['dark'] < 0.25))]
    print(f'\nDark share against this run\'s own pictures of the same tile: {len(dflag)} of {len(res)} flagged')
    for x in sorted(dflag, key=lambda x: x['r']['frame']):
        print('   %-52s %-6s %-16s dark %.2f (median %.2f)  %s' % (x['r']['frame'], x['exp'], x['kind'], x['dark'], float(np.median(grp[dkey(x)])),
              x['r']['verdict'][:40]))

    # Neighbour test.
    flag = [x for x in res if x['nb'] and max(s for _, s in x['nb'].values()) > x['score'] + MARGIN]
    print(f'\nNeighbour test: pictures where a neighbouring square\'s tile (different look) fits better by over {MARGIN}: '
          f'{len(flag)} of {sum(1 for x in res if x["nb"])} ({100 * len(flag) / max(1, sum(1 for x in res if x["nb"])):.1f}%)')
    print('  which neighbour: ' + ', '.join(f'{a} {b}' for a, b in Counter(max(x['nb'], key=lambda k: x['nb'][k][1]) for x in flag).most_common()))
    print('  of them the detector trusted: %d' % sum(x['trusted'] for x in flag))
    print('  by robot: ' + ', '.join(f'{a} {b}' for a, b in Counter(x['r']['robot'] + ' ' + x['r']['host'][-8:] for x in flag).most_common()))
    print('  by expected kind: ' + ', '.join(f'{a} {b}' for a, b in Counter(x['kind'] for x in flag).most_common()))
    flag.sort(key=lambda x: x['score'] - max(s for _, s in x['nb'].values()))
    print('  worst:')
    for x in flag[:25]:
        k = max(x['nb'], key=lambda k: x['nb'][k][1])
        print('   %-52s expected %-6s %.2f  %s %-6s %.2f  best %-6s %.2f  %s' % (x['r']['frame'], x['exp'], x['score'], k, x['nb'][k][0], x['nb'][k][1],
              x['best'], x['bscore'], 'trusted' if x['trusted'] else ''))
    if '--draw' in sys.argv:
        out = '/tmp/claude-1000/s/402227987693/scratchpad/tile_draw'
        os.makedirs(out, exist_ok=True)
        for x in flag[:int(sys.argv[sys.argv.index('--draw') + 1])]: draw(x, out)
        print(f'\nDrew to {out}')
    return res


def draw(x, out):
    """The frame with the sampled patch outlined, and beside it the patch, the expected tile and the best neighbour."""
    r = x['r']; f = x['f']
    im = Image.open(PHASE + r['frame']).convert('RGB'); dr = ImageDraw.Draw(im)
    for X, Z in ((XS[0], ZS[0]), (XS[-1], ZS[0]), (XS[-1], ZS[-1]), (XS[0], ZS[-1])): pass
    pts = [(x['vx'] + F * X / Z, x['vy'] + F * x['h'] / Z) for X, Z in ((XS[0], ZS[0]), (XS[-1], ZS[0]), (XS[-1], ZS[-1]), (XS[0], ZS[-1]))]
    dr.polygon(pts, outline=(255, 255, 0))
    obs = observe(luma(r['frame']), x['vx'], x['vy'], x['h'])[::-1]     # far rows at the top
    def tile_view(code):
        T = oriented(code, f)
        X, Z = np.meshgrid(XS, ZS[::-1])
        u = X + x['side']; v = x['ahead'] - Z
        j = np.clip(((u + HALF) / SQ * 64).astype(int), 0, 63); i = np.clip((v / SQ * 64).astype(int), 0, 63)
        return T[i, j]
    k = max(x['nb'], key=lambda k: x['nb'][k][1])
    panels = [obs, tile_view(x['exp']), tile_view(x['nb'][k][0])]
    W = 4
    canvas = Image.new('RGB', (640 + 3 * (len(XS) * W + 10), 480), (40, 40, 40))
    canvas.paste(im, (0, 0))
    cd = ImageDraw.Draw(canvas)
    for n, p in enumerate(panels):
        p = (p - p.min()) / (np.ptp(p) + 1e-9) * 255
        pi = Image.fromarray(p.astype(np.uint8)).resize((len(XS) * W, len(ZS) * W), Image.NEAREST)
        ox = 650 + n * (len(XS) * W + 10)
        canvas.paste(pi.convert('RGB'), (ox, 40))
        cd.text((ox, 20), ['picture', 'expected ' + x['exp'], k + ' ' + x['nb'][k][0]][n], fill=(255, 255, 0))
    cd.text((5, 5), r['frame'][:40], fill=(255, 255, 0))
    canvas.save(os.path.join(out, r['frame'].replace('.jpg', '_tile.jpg')))


if __name__ == '__main__':
    main()
