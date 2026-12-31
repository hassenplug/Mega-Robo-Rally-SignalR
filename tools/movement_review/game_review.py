"""Movement review of games from the phase and move logs.
Usage: python3 game_review.py LABEL=FROM..TO [LABEL=FROM..TO ...]   (times as in the logs, e.g. 2026-12-11 20:30)
Logs: /home/mrr/images/phase/{phase,move}-log.csv, plus the phase-log-until-*.csv files kept when the
log's columns change. Forward reference 104 mm."""
import csv, glob, re, sys, statistics as st
from collections import defaultdict, Counter
from datetime import datetime as D
P=[r for f in sorted(glob.glob('/home/mrr/images/phase/phase-log*.csv')) for r in csv.DictReader(open(f))]
M=list(csv.DictReader(open('/home/mrr/images/phase/move-log.csv')))
def pct(v,p): v=sorted(v); return v[min(len(v)-1,int(p*len(v)))] if v else float('nan')
def med(v): return st.median(v) if v else float('nan')
def wrap(x): return ((x+180)%360)-180
def num(s): return float(s.replace('-+','-'))
for arg in sys.argv[1:]:
    g,rng=arg.split('='); lo,hi=rng.split('..')
    R=[r for r in P if lo<=r['time']<hi and not r['frame'].endswith('_check.jpg')]
    C=[r for r in P if lo<=r['time']<hi and r['frame'].endswith('_check.jpg')]
    tr=[r for r in R if r['verdict']=='trusted']
    side=[abs(float(r['side_mm'])) for r in tr]; yaw=[abs(float(r['yaw_deg'])) for r in tr]
    fa=[float(r['ahead_mm']) for r in tr if r['ahead_mm']]; fe=[abs(x-104) for x in fa]
    print(f"== {g}: turns {max(int(r['turn']) for r in R)}, frames {len(R)}, trusted {len(tr)} ({100*len(tr)/len(R):.0f}%), checks {len(C)}")
    print('  side median %.1f p90 %.1f under8 %.0f%% over20 %d (%.1f%%)'%(med(side),pct(side,.9),100*sum(s<8 for s in side)/len(side),sum(s>20 for s in side),100*sum(s>20 for s in side)/len(side)))
    print('  cam yaw median %.2f p90 %.2f'%(med(yaw),pct(yaw,.9)))
    print('  fwd readings %d err median %.1f p90 %.1f under8 %.0f%% over20 %d; >140: %d'%(len(fa),med(fe),pct(fe,.9),100*sum(e<8 for e in fe)/max(1,len(fe)),sum(e>20 for e in fe),sum(x>140 for x in fa)))
    bc=Counter(re.sub(r' \(.*','',r['board_check']) for r in R if r.get('board_check'))
    if bc: print('  board check: '+', '.join(f'{k} {v}' for k,v in bc.most_common()))
    acts=[r['action'] for r in R]
    cap=[r for r in R if '(capped)' in r['plan']]   # readings 20-35 mm nudged 20 mm (PhaseCorrection.LargeEnabled, 2026-12-30)
    left=sum('left for the GM' in r['plan'] for r in R)
    if cap or left: print('  over 20 mm: capped nudges %d, left for the GM %d'%(len(cap),left))
    for r in cap:
        ck=[c for c in C if c['host']==r['host'] and c['turn']==r['turn'] and c['phase']==r['phase']]
        print('    %s %s: %s -> %s'%(r['frame'][:40],re.sub(r'.*?([a-z]+ [-+\d.]+ mm is over 20 mm: nudge 20 mm \w+).*',r'\1',r['plan']),r['action'][:40],ck[0]['action'][:90] if ck else 'no check'))
    print('  nudges sideways %d forward/back %d; robot ahead %d'%(sum('nudged sideways' in a for a in acts),sum('nudged forward' in a or 'nudged back' in a for a in acts),sum(r['robot_ahead']=='1' for r in R)))
    bt=[r for r in R if r.get('belt_verdict')]   # belt ahead (since 2026-12-20): the belt reading, acted on or not
    if bt: print('  belt ahead %d: read %d, nudged sideways %d; %s'%(len(bt),sum(bool(r['belt_side_mm']) for r in bt),sum(r['plan'].startswith('belt') and 'nudged sideways' in r['action'] for r in bt),', '.join(f'{k} {v}' for k,v in Counter(re.sub(r' \(.*','',r['belt_verdict']) for r in bt).most_common())))
    fb=[r for r in bt if r.get('far_verdict')]   # the square beyond, when the near belt reading has nothing (PhaseCorrection.FarEnabled, 2026-12-30)
    if fb: print('  beyond (belt ahead, square beyond readable) %d: read %d, nudged sideways %d; %s'%(len(fb),sum(bool(r['far_side_mm']) for r in fb),sum('beyond ' in r['plan'] and 'nudged sideways' in r['action'] for r in fb),', '.join(f'{k} {v}' for k,v in Counter(r['far_verdict'] for r in fb).most_common())))
    for kind,pat,ref in [('side',r'(?<!belt )(?<!beyond )sideways ([-+\d.]+) -> ([-+\d.]+) mm, moved ([-+\d.]+) mm \(asked ([-+\d]+)\)',0),('belt side',r'belt sideways ([-+\d.]+) -> ([-+\d.]+) mm, moved ([-+\d.]+) mm \(asked ([-+\d]+)\)',0),('beyond side',r'beyond sideways ([-+\d.]+) -> ([-+\d.]+) mm, moved ([-+\d.]+) mm \(asked ([-+\d]+)\)',0),('fwd',r'ahead ([\d.]+) -> ([\d.]+) mm, moved forward ([-+\d.]+) mm \(asked ([-+\d]+)\)',104)]:
        rat=[];left=[];bad=0
        for r in C:
            m=re.search(pat,r['action'])
            if not m: continue
            x=num(m[3])/float(m[4]); rat.append(x); bad+= x<0.3 or x>2; left.append(abs(num(m[2])-ref))
        if rat: print('  %s checks %d ratio median %.2f p10 %.2f p90 %.2f misses %d; left median %.1f p90 %.1f'%(kind,len(rat),med(rat),pct(rat,.1),pct(rat,.9),bad,med(left),pct(left,.9)))
    sp=defaultdict(list)
    for r in P:
        if lo<=r['time']<hi: sp[(r['turn'],r['phase'])].append(D.strptime(r['time'],'%Y-%m-%d %H:%M:%S'))
    s=[(max(v)-min(v)).total_seconds() for v in sp.values()]
    print('  picture span median %.0f s max %.0f s'%(med(s),max(s)))
    MM=[m for m in M if lo<=m['time']<hi]
    T=[m for m in MM if m['kind']=='turn' and m['target_heading']]
    for k in ['-90.0','90.0','180.0']:
        e=[wrap(float(m['heading_after'])-float(m['target_heading'])) for m in T if m['nominal_deg']==k]
        if e: print('  turn %6s n %3d end error median %+.2f |p90| %.2f'%(k,len(e),med(e),pct([abs(x) for x in e],.9)))
    mv=[m for m in MM if m['kind']=='move' and m['target_heading']]
    he=[abs(wrap(float(m['heading_before'])-float(m['target_heading']))) for m in mv]; he=[x for x in he if x<10]
    print('  IMU heading err at moves median %.2f p90 %.2f'%(med(he),pct(he,.9)))
    # IMU creep while standing still: heading change over 1-10 minute gaps between a robot's logged rows
    # (moves, turns, imu_calibrate), jumps over 5 degrees left out; median per robot, deg/min.
    creep=defaultdict(list); prev={}
    for m in sorted(MM,key=lambda m:(m['robot_id'],m['time'])):
        p=prev.get(m['robot_id']); prev[m['robot_id']]=m
        if not p or p['host']!=m['host'] or not p['heading_after'] or not m['heading_before']: continue
        dt=(D.fromisoformat(m['time'])-D.fromisoformat(p['time'])).total_seconds()
        d=wrap(float(m['heading_before'])-float(p['heading_after']))
        if 60<=dt<=600 and abs(d)<5: creep[m['host']].append(d/(dt/60))
    cal=sum(m['kind']=='imu_calibrate' for m in MM)
    print('  IMU creep while still (deg/min, median per robot): '+', '.join('%s %+.2f (n%d)'%(h[-6:],med(v),len(v)) for h,v in sorted(creep.items()) if len(v)>=3)+'; IMU recalibrations %d'%cal)
    names={}
    for r in P:
        if lo<=r['time']<hi: names[r['host']]=r['robot']
    print('  per robot:   host          name        trusted side med/p90 >20 | cam yaw signed med, |p90| | IMU hdg chg/move mean | IMU err at moves med/p90')
    for h in sorted(set(m['host'] for m in MM)):
        t=[r for r in tr if r['host']==h]
        v=[abs(float(r['side_mm'])) for r in t]; y=[float(r['yaw_deg']) for r in t]
        ch=[float(m['heading_change']) for m in MM if m['host']==h and m['kind']=='move']
        e=[abs(wrap(float(m['heading_before'])-float(m['target_heading']))) for m in mv if m['host']==h]; e=[x for x in e if x<10]
        print('    %-13s %-10s %4d  %4.1f/%5.1f %2d | %+5.2f %5.2f | %+5.2f | %.2f/%.2f'%(h,names.get(h,''),len(t),med(v),pct(v,.9),sum(x>20 for x in v),med(y),pct([abs(x) for x in y],.9),st.mean(ch) if ch else float('nan'),med(e),pct(e,.9)))
