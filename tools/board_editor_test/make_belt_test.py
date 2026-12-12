import sys, os, pathlib

src, out = sys.argv[1], sys.argv[2]
BASE = pathlib.Path(os.path.dirname(os.path.abspath(src))).as_uri() + '/'
html = open(src, encoding='utf-8').read().replace('\r\n', '\n')

STUB = r'''
<script>
// Real belt templates from install/MRRDatabase.sql (BoardID 0). Action = [squareAction, sequence, phase, parameter].
const M = (s, p) => [12, s, 31, 1];
const TYPES = {
  0:  [],
  10: [[12,3,31,1]],
  11: [[12,3,31,1],[13,4,31,1]],
  12: [[12,3,31,1],[13,4,31,2]],
  13: [[12,3,31,1],[26,4,31,1]], 14: [[12,3,31,1],[26,4,31,1]], 15: [[12,3,31,1],[26,4,31,1]], 16: [[12,3,31,1],[26,4,31,1]],
  20: [[12,1,31,1],[12,3,31,1]],
  21: [[12,1,31,1],[13,2,31,1],[12,3,31,1],[13,4,31,1]],
  22: [[12,1,31,1],[13,2,31,2],[12,3,31,1],[13,4,31,2]],
  23: [[12,1,31,1],[26,2,31,1],[12,3,31,1],[26,4,31,1]], 24: [[12,1,31,1],[26,2,31,1],[12,3,31,1],[26,4,31,1]],
  25: [[12,1,31,1],[26,2,31,1],[12,3,31,1],[26,4,31,1]], 26: [[12,1,31,1],[26,2,31,1],[12,3,31,1],[26,4,31,1]],
  40: [],
  200: [],
};
const FAKE_TYPES = Object.entries(TYPES).map(([t, acts]) => ({
  name: 'T' + t, typeId: +t, defaultRotation: +t >= 10 && +t < 30 ? 1 : 0, canRotate: +t >= 10 && +t < 30,
  actions: acts.map(a => ({ squareAction: a[0], actionName: '', sequence: a[1], phase: a[2], parameter: a[3] })) }));
// 8x8 board: a pit at (5,0) and a wall tile carrying a BlockDirection action on (0,6) is added by the test.
const FAKE_ITEMS = [{x:5,y:0,squareType:40,rotation:0}];
const json = o => Promise.resolve({ ok: true, json: () => Promise.resolve(o) });
window.fetch = (url) => {
  url = String(url);
  if (url.endsWith('/types')) return json(FAKE_TYPES);
  if (url.endsWith('/boards')) return json({ boards: [{ BoardID: 7, BoardName: 'T', X: 8, Y: 8 }] });
  if (url.endsWith('/gamedata')) return json({ gameData: [] });
  if (/\/api\/boardeditor\/7$/.test(url)) return json({ boardId: 7, boardName: 'T', x: 8, y: 8, laserDamage: 1, phaseCount: 5, gameType: 0, items: FAKE_ITEMS, actions: [] });
  return Promise.resolve({ ok: false, json: () => Promise.resolve({}) });
};
</script>
'''

TEST = r'''
<pre id="result"></pre>
<script>
(async () => {
  const log = [];
  const check = (name, ok, extra) => log.push((ok ? 'PASS ' : 'FAIL ') + name + (ok ? '' : '  -> ' + (extra === undefined ? '' : extra)));
  const msg = () => document.getElementById('beltMsg').textContent;
  const t = (x, y) => grid[y][x].squareType;
  const r = (x, y) => grid[y][x].rotation;
  const desc = (x, y) => `(${x},${y}) type ${t(x,y)} rot ${r(x,y)}`;
  const is = (x, y, type, rot) => t(x, y) === type && r(x, y) === rot;
  const moveParam = (x, y) => grid[y][x].actions.filter(a => a.squareAction === 12 || a.squareAction === 26).map(a => a.parameter);
  const click = (x, y) => document.getElementById(`cell-${x}-${y}`).dispatchEvent(new MouseEvent('mousedown', { button: 0, bubbles: true }));
  const key = (k, opts) => document.dispatchEvent(new KeyboardEvent('keydown', Object.assign({ key: k, bubbles: true }, opts)));
  // New empty 8x8 board (pit at (5,0)), belt mode on, regular belts.
  const fresh = () => {
    if (belt) stopBeltMode();
    buildGrid(8, 8); grid[0][5] = { squareType: 40, rotation: 0, actions: [] }; renderGrid();
    document.getElementById('beltKind').value = 'regular';
    toggleBeltMode();
  };
  try {
    await new Promise(res => setTimeout(res, 300));
    check('board loaded 8x8', grid.length === 8 && grid[0].length === 8);
    check('belt templates loaded', squareTypes.length > 10, squareTypes.length);

    toggleBeltMode();
    check('mode on', belt !== null && document.getElementById('btnBelt').textContent === 'Stop extending');
    toggleBeltMode();
    check('toggle turns it off', belt === null && document.getElementById('btnBelt').textContent === 'Extend belt');

    // ---- 1. start, straight run, turns ----
    fresh();
    click(1, 5);
    check('start: blank square becomes a regular belt, Up', is(1,5,10,1) && belt.end.x === 1 && belt.end.y === 5, desc(1,5));
    click(1, 2);
    check('straight run up', is(1,5,10,1) && is(1,4,10,1) && is(1,3,10,1) && is(1,2,10,1), [desc(1,5),desc(1,4),desc(1,3),desc(1,2)]);
    check('end is the clicked square', belt.end.x === 1 && belt.end.y === 2);
    check('Move parameter follows rotation', moveParam(1,3).join() === '1', moveParam(1,3));
    check('end square is outlined', document.getElementById('cell-1-2').classList.contains('belt-end'));
    click(4, 2);
    check('up then right: old end (1,2) is a CW turn pointing right', is(1,2,11,2), desc(1,2));
    check('run right is straight', is(2,2,10,2) && is(3,2,10,2) && is(4,2,10,2), [desc(2,2),desc(3,2),desc(4,2)]);
    check('turn keeps Rotate (13, param 1) and Move param 2',
      grid[2][1].actions.some(a => a.squareAction === 13 && a.parameter === 1) && moveParam(1,2).join() === '2', JSON.stringify(grid[2][1].actions));
    check('(1,3) below the turn is unchanged', is(1,3,10,1), desc(1,3));
    check('old end lost its outline', !document.getElementById('cell-1-2').classList.contains('belt-end'));
    click(4, 4);
    check('right then down: (4,2) is a CW turn pointing down', is(4,2,11,3) && is(4,3,10,3) && is(4,4,10,3), [desc(4,2),desc(4,3),desc(4,4)]);

    // ---- 2. undo ----
    click(2, 4);
    check('down then left: (4,4) is a CW turn pointing left', is(4,4,11,4) && is(3,4,10,4) && is(2,4,10,4), [desc(4,4),desc(3,4),desc(2,4)]);
    undoBelt();
    check('undo restores (4,4) and removes the run', is(4,4,10,3) && t(3,4) === 0 && t(2,4) === 0, [desc(4,4), t(3,4), t(2,4)]);
    check('undo puts the end back at (4,4)', belt.end.x === 4 && belt.end.y === 4);
    key('Backspace');
    check('Backspace undoes the previous extension', t(4,4) === 0 && t(4,3) === 0 && is(4,2,10,2) && belt.end.x === 4 && belt.end.y === 2, desc(4,2));
    key('z', { ctrlKey: true });
    check('Ctrl+Z undoes too', t(4,2) === 0 && t(3,2) === 0 && is(1,2,10,1) && belt.end.x === 1 && belt.end.y === 2, desc(1,2));

    // ---- 3. merges ----
    fresh();
    click(4, 1); click(4, 5);                       // vertical belt, pointing down? (heads up first, then reorients)
    check('belt (4,1)->(4,5) points down', is(4,1,10,3) && is(4,5,10,3), [desc(4,1), desc(4,5)]);
    key('Escape');
    click(2, 3); click(4, 3);                       // from the west into the middle of it
    check('west belt points right', is(2,3,10,2) && is(3,3,10,2), [desc(2,3), desc(3,3)]);
    check('from the west into a down belt = merge RIGHT (14), Move/Optional params = 3', is(4,3,14,3) && moveParam(4,3).join() === '3,3', desc(4,3) + moveParam(4,3));
    check('merging ends the belt', belt.end === null && msg().startsWith('Merged'), msg());
    click(6, 3); click(4, 3);                       // and from the east
    check('plus from the east = merge ALL (16)', is(4,3,16,3), desc(4,3));
    check('east belt points left', is(5,3,10,4) && is(6,3,10,4), [desc(5,3), desc(6,3)]);

    // ---- 4. both sides, nothing behind ----
    fresh();
    click(4, 4); key('Escape');                     // a single tile, heading up
    click(2, 4); click(4, 4);                       // feeder from the west
    check('feeder on the left of a lone belt: it becomes a CCW turn (12)', is(4,4,12,1), desc(4,4));
    click(6, 4); click(4, 4);                       // feeder from the east
    check('left + right, nothing behind = merge BOTH SIDES (15)', is(4,4,15,1), desc(4,4));

    // ---- 5. a belt placed right in front of another merges into it ----
    fresh();
    click(3, 6); click(3, 4);  key('Escape');       // vertical belt (3,6)->(3,4) pointing up
    click(3, 2); click(3, 3);                       // new belt starting at (3,2), going down into (3,4)? (3,3) is blank
    fresh();
    click(1, 3); click(4, 3); key('Escape');        // (1,3)->(4,3) pointing right, ending at (4,3)
    click(4, 5); click(4, 4);                       // from below, pointing up into (4,3)
    check('belt pointing up into the end of a right belt: (4,3) merges from its right side', is(4,3,14,2), desc(4,3));

    // ---- 6. express + CCW ----
    fresh();
    document.getElementById('beltKind').value = 'express';
    click(0, 0);
    check('express start is type 20', is(0,0,20,1), desc(0,0));
    click(0, 1);
    check('express straight down', is(0,0,20,3) && is(0,1,20,3), [desc(0,0), desc(0,1)]);
    click(2, 1);
    check('express: down then right = CCW turn (22)', is(0,1,22,2) && is(1,1,20,2) && is(2,1,20,2), [desc(0,1), desc(1,1), desc(2,1)]);
    check('express CCW turn keeps both rotate steps (2 and 4) with param 2',
      grid[1][0].actions.filter(a => a.squareAction === 13).map(a => a.sequence + ':' + a.parameter).join() === '2:2,4:2', JSON.stringify(grid[1][0].actions));
    key('Escape');
    document.getElementById('beltKind').value = 'regular';
    click(2, 1);
    check('clicking an express belt continues it and sets the kind to Express', belt.end.x === 2 && belt.end.y === 1 && document.getElementById('beltKind').value === 'express');
    click(2, 3);
    check('express continues express; old end turns CW (21)', is(2,1,21,3) && is(2,2,20,3) && is(2,3,20,3), [desc(2,1), desc(2,2), desc(2,3)]);

    // ---- 7. L routes ----
    fresh();
    click(7, 4); click(5, 2);                       // lone tile heads up; target is ahead (up) and left -> up first
    check('L route: up first, then left', is(7,4,10,1) && is(7,3,10,1) && is(7,2,12,4) && is(6,2,10,4) && is(5,2,10,4), [desc(7,4), desc(7,3), desc(7,2), desc(6,2), desc(5,2)]);
    fresh();
    click(7, 2); click(5, 4);                       // target is behind the heading -> sideways first
    check('L route behind the heading: left first, then down', is(7,2,10,4) && is(6,2,10,4) && is(5,2,11,3) === false && t(5,3) !== 0 && is(5,4,10,3) && t(7,3) === 0, [desc(7,2), desc(6,2), desc(5,2), desc(5,3), desc(5,4), t(7,3)]);
    check('L corner at (5,2) is a CCW turn pointing down', is(5,2,12,3), desc(5,2));

    // ---- 8. blocked, nothing changes ----
    fresh();
    click(2, 0);
    click(7, 0);                                    // along row 0, through the pit at (5,0)
    check('blocked by the pit: message', msg().includes('not empty'), msg());
    check('blocked: nothing placed along the way', t(3,0) === 0 && t(4,0) === 0 && is(2,0,10,1), [desc(2,0), t(3,0), t(4,0)]);
    check('blocked: the end is still (2,0) and the pit is untouched', belt.end.x === 2 && belt.end.y === 0 && t(5,0) === 40);
    click(2, 0);
    check('clicking the end again does nothing', msg().startsWith('That is already') && is(2,0,10,1), msg());

    // ---- 9. cannot go back over the feeder ----
    fresh();
    click(1, 7); click(1, 6); click(1, 7);
    check('going back over the feeder is refused', msg().includes('cannot go back'), msg());
    check('refused move left everything as it was', is(1,7,10,1) && is(1,6,10,1), [desc(1,7), desc(1,6)]);

    // ---- 10. non-belt actions survive a retype ----
    fresh();
    grid[6][4].actions.push({ squareAction: 18, sequence: 0, phase: 31, parameter: 2 });
    click(4, 6); click(4, 7);
    check('a wall action on the belt tile is kept', grid[6][4].actions.some(a => a.squareAction === 18), JSON.stringify(grid[6][4].actions));

    // ---- 11. mode interaction ----
    key('Escape'); key('Escape');
    check('Esc ends the belt, a second Esc leaves the mode', belt === null);
    toggleBeltMode();
    selectPaletteType(40, 0);
    check('choosing a palette tile leaves belt mode', belt === null && activeTypeId === 40);
    activeTypeId = null; paletteCell = null;
    const before = t(0, 7);
    click(0, 7);
    check('mode off: a click places no belt', t(0,7) === before && !(t(0,7) >= 10 && t(0,7) <= 26));
    check('board marked dirty by the edits', isDirty === true);
    fresh();
    grid[7][7] = { squareType: 100, rotation: 0, actions: [{ squareAction: 16, sequence: 1, phase: 31, parameter: 1 }] };
    toggleNumbering();
    check('starting Number in order leaves belt mode', numbering !== null && belt === null);
    toggleBeltMode();
    check('starting belt mode stops numbering', numbering === null && belt !== null);
    stopBeltMode();
    check('stopBeltMode clears the outline and the message', msg() === '' && document.querySelectorAll('.belt-end').length === 0);
  } catch (e) {
    log.push('FAIL exception: ' + e.message + '\n' + e.stack);
  }
  document.getElementById('result').textContent = log.join('\n');
})();
</script>
'''

assert html.count('<head>') == 1 and html.rstrip().endswith('</html>')
html = html.replace('<head>', '<head><base href="' + BASE + '">' + STUB, 1)
html = html.rstrip()[:-len('</html>')].rstrip()
assert html.endswith('</body>')
html = html[:-len('</body>')] + TEST + '</body></html>'
open(out, 'w', encoding='utf-8').write(html)
print('wrote', out)
