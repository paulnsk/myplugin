// node stand-sign-vs-3d.js hierarchy-test-scene.json DUMP.json P1,P2R — светильники: формула стенда R(-угол маркера) и обратный знак против 3D
const fs = require('fs');
const [scenePath, dumpPath, roots] = process.argv.slice(2);
const s = JSON.parse(fs.readFileSync(scenePath, 'utf8').replace(/^﻿/, ''));
const d = JSON.parse(fs.readFileSync(dumpPath, 'utf8'));
const byKey = new Map(s.Contours.map(c => [c.Key, c]));
const rootSet = new Set(roots.split(','));
const marker = c => c.Markers.find(m => m.IsMain) || c.Markers[0];
const rot = (p, deg) => { const r = deg * Math.PI / 180, c = Math.cos(r), sn = Math.sin(r); return [p[0] * c - p[1] * sn, p[0] * sn + p[1] * c, p[2]]; };
function place(c, p, sign) {
  const m = marker(c); if (!m) return null;
  let l = rot([p[0] - m.X, p[1] - m.Y, p[2]], -sign * m.Rotation); l[2] += m.Height;
  if (rootSet.has(c.Key)) return l;
  if (!c.ParentKey) return null;
  return place(byKey.get(c.ParentKey), [l[0] + m.X, l[1] + m.Y, l[2]], sign);
}
const ents = new Map(d.entities.filter(e => e.source && e.source.ifcId).map(e => [e.source.ifcId, e]));
const stat = { 1: [], [-1]: [] }; let n = 0, missing = 0;
for (const o of s.Objects.filter(o => o.Kind === 'Light')) {
  const p = [o.Points[0][0], o.Points[0][1], o.Points[0][2] + o.Height];
  const c = byKey.get(o.ContourKey);
  const e1 = place(c, p, 1); if (!e1) continue;
  const e = ents.get(o.Id); if (!e) { missing++; continue; }
  n++;
  const cx = (e.extents.min[0] + e.extents.max[0]) / 2, cy = (e.extents.min[1] + e.extents.max[1]) / 2;
  for (const sign of [1, -1]) { const q = place(c, p, sign); stat[sign].push(Math.hypot(q[0] - cx, q[1] - cy)); }
}
const f = a => a.length ? `max ${Math.max(...a).toFixed(3)}, в 0.01 мм: ${a.filter(x => x < 0.01).length}/${a.length}` : '-';
console.log(`${roots}: светильников ${n} (нет в 3D ${missing}); стенд R(-угол): ${f(stat[1])}; обратный R(+угол): ${f(stat[-1])}`);
