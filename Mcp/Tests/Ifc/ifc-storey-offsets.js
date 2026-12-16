// node ifc-storey-offsets.js A.ifc B.ifc [C.ifc] — этажи с одним GlobalId: вектор «точка этажа → центр AABB элемента» по общим элементам
const fs = require('fs');
const { read, sub, len } = require('./ifc-model');
const load = p => {
  const m = read(p), text = fs.readFileSync(p, 'latin1'), byId = new Map();
  for (const x of [...m.elements.values(), ...m.spatial.values()]) byId.set(String(x.id).replace('#', ''), x);
  const owner = new Map(); const re = /IFCRELCONTAINEDINSPATIALSTRUCTURE\([^;]*?,\(([^)]*)\),#(\d+)\);/g; let r;
  while ((r = re.exec(text))) for (const i of r[1].split(',').map(s => s.trim().replace('#', '')).filter(Boolean)) { const e = byId.get(i); if (e) owner.set(e.gid, byId.get(r[2])); }
  return { p: p.split(/[\\/]/).pop(), m, owner };
};
const files = process.argv.slice(2).map(load);
const c = b => [0, 1, 2].map(k => (b.min[k] + b.max[k]) / 2);
const [a, ...others] = files;
const storeys = [...a.m.spatial.values()].filter(s => s.type === 'IFCBUILDINGSTOREY');
for (const s of storeys) {
  const line = [`${s.name} ${s.gid}`];
  for (const o of others) {
    const s2 = o.m.spatial.get(s.gid); if (!s2) continue;
    let n = 0, maxD = 0, maxL = 0;
    for (const [gid, st] of a.owner) {
      if (st.gid !== s.gid) continue;
      const e1 = a.m.elements.get(gid), e2 = o.m.elements.get(gid); if (!e2 || !e1.box || !e2.box || o.owner.get(gid)?.gid !== s.gid) continue;
      const v1 = sub(c(e1.box), s.m.t), v2 = sub(c(e2.box), s2.m.t);
      maxD = Math.max(maxD, len(sub(v1, v2))); maxL = Math.max(maxL, Math.abs(len(v1) - len(v2))); n++;
    }
    line.push(`vs ${o.p}: общих ${n}, max|Δвектора| ${maxD.toFixed(3)}, max|Δдлины| ${maxL.toFixed(3)}; точка A (${s.m.t.map(x => x.toFixed(1))}) B (${s2.m.t.map(x => x.toFixed(1))})`);
  }
  console.log(line.join('\n   '));
}
