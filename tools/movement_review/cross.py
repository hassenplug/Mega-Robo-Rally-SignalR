# Prototype: forward/back position from the cross seams inside the robot's own column.
# Inputs per frame: vanishing point (vx, vy, normalized) and the column seam slopes bl, br (dx/dy),
# from MRR.SeamDetector. A floor line Z mm ahead of the camera sits at image row y = vy + F/Z,
# F = f*h. Two consecutive cross seams one square apart give Z1 = 76.2 / ((y1-vy)/(y2-vy) - 1),
# with no lens constant; F = (y1-vy)*Z1 must then come out the same for every frame of one camera.
import numpy as np
from PIL import Image

W, H = 640, 480

def box_mean(g, r):
    p = np.pad(g, r + 1, mode='edge'); c = p.cumsum(0).cumsum(1); k = 2 * r + 1
    return (c[k:, k:] - c[:-k, k:] - c[k:, :-k] + c[:-k, :-k])[:g.shape[0], :g.shape[1]] / (k * k)

def ridge_flat(g):
    """Dark pixels with lighter floor a few px above AND below: thin, flat dark lines."""
    dark = g < 0.80 * box_mean(g, 16)
    out = np.zeros_like(dark)
    for d in range(2, 11):
        up = np.zeros_like(dark); dn = np.zeros_like(dark)
        up[d:, :] = ~dark[:-d, :]; dn[:-d, :] = ~dark[d:, :]
        out |= dark & up & dn
    return out

def cross_seams(path, vx, vy, bl, br, inset=0.12, min_score=0.55):
    g = np.asarray(Image.open(path).convert('L'), dtype=np.float32)
    rid = ridge_flat(g)
    # allow +-1 px: a seam row is a hit if any of y-1..y+1 is ridge
    rid3 = rid.copy(); rid3[1:] |= rid[:-1]; rid3[:-1] |= rid[1:]
    px, py = vx * W, vy * H
    rows = []
    for y in range(int(py) + 12, H):
        xl = px + bl * (y - py); xr = px + br * (y - py)
        a, b = xl + inset * (xr - xl), xr - inset * (xr - xl)
        a, b = max(0, int(np.ceil(a))), min(W - 1, int(np.floor(b)))
        if b - a < 30: rows.append((y, 0, 0)); continue
        best = (0, 0)
        xs = np.arange(a, b + 1); xc = (a + b) / 2
        for t in np.arange(-0.06, 0.0601, 0.005):
            ys = np.round(y + t * (xs - xc)).astype(int)
            ok = (ys >= 0) & (ys < H)
            sc = rid3[ys[ok], xs[ok]].mean() if ok.any() else 0
            if sc > best[0]: best = (sc, t)
        rows.append((y, best[0], best[1]))
    sc = np.array([r[1] for r in rows]); ys = np.array([r[0] for r in rows])
    peaks = []
    for i in np.argsort(-sc):
        if sc[i] < min_score: break
        if all(abs(ys[i] - p[0]) > 6 for p in peaks): peaks.append((int(ys[i]), float(sc[i])))
    peaks.sort(key=lambda p: -p[0])           # nearest (lowest in the frame) first
    return peaks

def forward(path, vx, vy, bl, br):
    peaks = cross_seams(path, vx, vy, bl, br)
    py = vy * H
    if len(peaks) < 2: return None, peaks
    y1, y2 = peaks[0][0], peaks[1][0]
    r = (y1 - py) / (y2 - py)
    if r <= 1.05: return None, peaks
    z1 = 76.2 / (r - 1)
    h = 76.2 / (br - bl)
    return dict(z1=z1, y1=y1, y2=y2, F=(y1 - py) * z1, f=(y1 - py) * z1 / h, h=h, n=len(peaks)), peaks
