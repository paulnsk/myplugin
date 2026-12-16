// Сверка IFC-выгрузки по иерархии с 3D-выгрузкой той же иерархии.
// node ifc-vs-3d.js A.ifc DUMP.json [--tol 0.5] [--top 20]
// DUMP.json — dwg_entities_dump по DWG из hierarchy_3d_export; source.ifcId берётся из <DWG>.ids.json.
// Пары: по id (source.ifcId → GlobalId), иначе по имени, уникальному с обеих сторон, иначе по ближайшему габариту
// (среди объектов с тем же именем, если такие есть). Сравниваются мировые AABB.
// По расходящимся парам подбирается поворот и отражение в плане (Кабш): так виден перепутанный знак угла маркера.
// Если преобразование сводит расхождения, пары по габариту подбираются заново с ним.
'use strict';
const fs = require('fs');
const { read, guidToIfc, add, sub, mul, len } = require('./ifc-model');

const argv = process.argv.slice(2);
const option = (name, fallback) => {
  const i = argv.indexOf(name);
  if (i < 0) return fallback;
  const value = argv[i + 1];
  argv.splice(i, 2);
  return value;
};
const tol = Number(option('--tol', 0.5));
const top = Number(option('--top', 20));
if (argv.length !== 2) {
  console.error('node ifc-vs-3d.js A.ifc DUMP.json [--tol 0.5] [--top 20]');
  process.exit(2);
}

const fmt = v => v.map(x => x.toFixed(2)).join(', ');
const roundVec = v => fmt(v.map(x => Math.round(x / tol) * tol + 0));
const count = (items, key) => {
  const map = new Map();
  for (const x of items) { const k = key(x); map.set(k, (map.get(k) || 0) + 1); }
  return [...map].sort((a, b) => b[1] - a[1]);
};
const print = (title, rows, limit = top) => {
  console.log(`  ${title}: ${rows.length}`);
  for (const r of rows.slice(0, limit)) console.log('    ' + (Array.isArray(r) ? `${r[1]}\t${r[0]}` : r));
  if (rows.length > limit) console.log(`    ... ещё ${rows.length - limit}`);
};
const center = b => mul(add(b.min, b.max), 0.5);
const size = b => sub(b.max, b.min);
const boxDiff = (a, b) => Math.max(...sub(a.min, b.min).map(Math.abs), ...sub(a.max, b.max).map(Math.abs));
const score = (a, b) => len(sub(center(a), center(b))) + len(sub(size(a), size(b)));
const deg = r => r * 180 / Math.PI;

const ifc = read(argv[0]);
const dump = JSON.parse(fs.readFileSync(argv[1], 'utf8'));
const ifcItems = [...ifc.elements.values()].filter(x => x.box);
const dwgAll = dump.entities.map(e => ({
  e, name: (e.source && e.source.title) || e.block || null,
  gid: e.source && e.source.ifcId ? guidToIfc(e.source.ifcId) : null,
  box: e.extents ? { min: e.extents.min, max: e.extents.max } : null
}));
const dwg = dwgAll.filter(d => d.box);
const describeI = x => `IFC ${x.type.replace('IFC', '')} #${x.id} "${x.name}"`;
const describeD = d => `DWG ${d.e.handle} ${d.e.block || d.e.type}${d.e.source ? ` ${d.e.source.model} "${d.e.source.title || ''}"` : ''}`;

console.log(`IFC: ${argv[0]}\nDWG: ${dump.drawing}\nдопуск ${tol} мм`);
console.log(`  IFC элементов ${ifc.elements.size}, с габаритом ${ifcItems.length}`);
print('IFC НЕРАЗОБРАННЫЕ типы представления (вхождений)', [...ifc.unhandled]);
console.log(`  DWG объектов ${dump.total} (в дампе ${dump.entities.length}), с габаритом ${dwg.length}, с source ${dwgAll.filter(d => d.e.source).length}, ` +
  `с ifcId ${dwgAll.filter(d => d.gid).length}${dump.idsPath ? '' : ' — нет ids.json, сопоставление только по имени блока и габариту'}`);

let pairs = [];
const usedI = new Set(), usedD = new Set();
const take = (x, d, how) => { pairs.push({ x, d, how }); usedI.add(x); usedD.add(d); };
const restI = () => ifcItems.filter(x => !usedI.has(x));
const restD = () => dwg.filter(d => !usedD.has(d));

const idMissing = [];
for (const d of dwg) {
  if (!d.gid) continue;
  const x = ifc.elements.get(d.gid);
  if (x && x.box && !usedI.has(x)) take(x, d, 'id'); else idMissing.push(d);
}

const group = (items, key) => {
  const map = new Map();
  for (const it of items) { const k = key(it); if (k) { if (!map.has(k)) map.set(k, []); map.get(k).push(it); } }
  return map;
};
const namesD = group(restD(), d => d.name);
for (const [name, xs] of group(restI(), x => x.name)) {
  const ds = namesD.get(name);
  if (xs.length === 1 && ds && ds.length === 1) take(xs[0], ds[0], 'имя');
}

const identity = { apply: b => b };
function nearest(transform, how) {
  const items = restI(), candidates = restD().map(d => ({ d, box: transform.apply(d.box) }));
  const names = new Set(candidates.map(c => c.d.name).filter(Boolean));
  const found = [];
  for (const x of items) {
    const sameName = x.name && names.has(x.name);
    let best = null, bestScore = Infinity;
    for (const c of candidates) {
      if (sameName && c.d.name !== x.name) continue;
      const s = score(x.box, c.box);
      if (s < bestScore) { bestScore = s; best = c.d; }
    }
    if (best) found.push({ x, d: best, s: bestScore });
  }
  found.sort((p, q) => p.s - q.s);
  for (const f of found) if (!usedI.has(f.x) && !usedD.has(f.d)) take(f.x, f.d, how);
}
nearest(identity, 'габарит');

// После поворота AABB раздувается, поэтому с преобразованием мерой служит сдвиг центра, а не грани.
const measure = (transform, byCenter) => {
  for (const p of pairs) {
    const b = transform.apply(p.d.box);
    p.dist = byCenter ? len(sub(center(b), center(p.x.box))) : boxDiff(p.x.box, b);
    p.dc = sub(center(b), center(p.x.box));
    p.ds = sub(size(b), size(p.x.box));
  }
};
measure(identity, false);

// Кабш в плане: DWG-центры → IFC-центры поворотом (или отражением относительно оси X и поворотом) и сдвигом; z — средним сдвигом.
function fit(basis, reflect) {
  const a = basis.map(p => { const c = center(p.d.box); return [c[0], reflect ? -c[1] : c[1], c[2]]; });
  const b = basis.map(p => center(p.x.box));
  const mean = ps => mul(ps.reduce(add, [0, 0, 0]), 1 / ps.length);
  const ca = mean(a), cb = mean(b);
  let sx = 0, sy = 0;
  a.forEach((p, i) => {
    const u = sub(p, ca), v = sub(b[i], cb);
    sx += u[0] * v[0] + u[1] * v[1];
    sy += u[0] * v[1] - u[1] * v[0];
  });
  const theta = Math.atan2(sy, sx), c = Math.cos(theta), s = Math.sin(theta), dz = cb[2] - ca[2];
  const point = p => {
    const q = [p[0] - ca[0], (reflect ? -p[1] : p[1]) - ca[1]];
    return [c * q[0] - s * q[1] + cb[0], s * q[0] + c * q[1] + cb[1], p[2] + dz];
  };
  const apply = box => {
    const ps = [[box.min[0], box.min[1]], [box.max[0], box.min[1]], [box.min[0], box.max[1]], [box.max[0], box.max[1]]]
      .map(([x, y]) => point([x, y, 0]));
    return {
      min: [Math.min(...ps.map(p => p[0])), Math.min(...ps.map(p => p[1])), box.min[2] + dz],
      max: [Math.max(...ps.map(p => p[0])), Math.max(...ps.map(p => p[1])), box.max[2] + dz]
    };
  };
  const residuals = basis.map(p => len(sub(center(apply(p.d.box)), center(p.x.box))));
  const rms = Math.sqrt(residuals.reduce((sum, r) => sum + r * r, 0) / residuals.length);
  const t = point([0, 0, 0]);
  let text;
  if (!reflect) {
    // Неподвижная точка поворота: (I - R) p = t.
    const det = 2 - 2 * c;
    const pivot = det > 1e-12 ? [((1 - c) * t[0] - s * t[1]) / det, (s * t[0] + (1 - c) * t[1]) / det] : null;
    text = `поворот ${deg(theta).toFixed(4)}°` + (pivot ? ` вокруг (${fmt(pivot)}); если перепутан знак угла маркера: угол маркера ±${Math.abs(deg(theta / 2)).toFixed(4)}°, маркер в этой точке` : ', только сдвиг') +
      `; сдвиг (${fmt(t)})`;
  } else {
    const half = theta / 2, u = [Math.cos(half), Math.sin(half)], n = [-Math.sin(half), Math.cos(half)];
    const across = t[0] * n[0] + t[1] * n[1], glide = t[0] * u[0] + t[1] * u[1];
    text = `отражение относительно оси под углом ${deg(half).toFixed(4)}° через (${fmt(mul([n[0], n[1], 0], across / 2).slice(0, 2))}), скольжение вдоль оси ${glide.toFixed(2)}`;
  }
  return { apply, rms, max: Math.max(...residuals), text: `${text}; dz ${dz.toFixed(2)}`, reflect };
}

const report = (title, measureName) => {
  console.log(`\n=== ${title}`);
  print('пары по способу (всего / в допуске)', count(pairs, p => p.how).map(([how, n]) => [`${how}`, `${n} / ${pairs.filter(p => p.how === how && p.dist <= tol).length}`]));
  print('IFC без пары (по типам)', count(restI(), x => x.type));
  print('DWG без пары (по типам/блокам)', count(restD(), d => d.e.block || d.e.type));
  const diverged = pairs.filter(p => p.dist > tol).sort((p, q) => q.dist - p.dist);
  console.log(`  максимум ${measureName} ${Math.max(0, ...pairs.map(p => p.dist)).toFixed(3)}`);
  print(`расходится (${measureName}; сдвиг центра DWG−IFC; разница размеров)`, diverged
    .map(p => `[${p.how}] ${describeI(p.x)} ↔ ${describeD(p.d)}: ${p.dist.toFixed(2)}; центр (${fmt(p.dc)}); размер (${fmt(p.ds)})`));
  print('сводка сдвигов центра (округлено до допуска)', count(diverged, p => roundVec(p.dc)));
  print('сводка разниц размеров (округлено до допуска)', count(diverged, p => roundVec(p.ds)));
  return diverged;
};

console.log('\n=== НЕ НАЙДЕНЫ В IFC ПО id');
print('ifcId из ids.json без элемента IFC с габаритом', idMissing.map(d => `${describeD(d)} ifcId ${d.e.source.ifcId} → ${d.gid}`));
print('DWG без габарита', count(dwgAll.filter(d => !d.box), d => d.e.error ? `ошибка: ${d.e.error}` : d.e.block || d.e.type));

const rematch = (transform, how) => {
  for (const p of pairs.filter(p => p.how.startsWith('габарит'))) { usedI.delete(p.x); usedD.delete(p.d); }
  pairs = pairs.filter(p => !p.how.startsWith('габарит'));
  nearest(transform, how);
};
const bestFit = basis => [fit(basis, false), fit(basis, true)].sort((p, q) => p.rms - q.rms);

const diverged = report('СРАВНЕНИЕ БЕЗ ПРЕОБРАЗОВАНИЯ', 'отклонения граней');
const reliable = diverged.filter(p => p.how !== 'габарит');
const fromIds = reliable.length >= 2;
const basis = fromIds ? reliable : diverged;
if (basis.length >= 2) {
  const before = Math.sqrt(basis.reduce((sum, p) => sum + len(p.dc) ** 2, 0) / basis.length);
  console.log(`\n=== ПОДБОР ПОВОРОТА/ОТРАЖЕНИЯ по ${basis.length} расходящимся парам (${fromIds ? 'id/имя' : 'по габариту, с уточнением пар'}); rms сдвига центра до: ${before.toFixed(2)}`);
  let fits = bestFit(basis);
  // Без надёжных пар уточняем по-ICP: пары по габариту заново с найденным преобразованием, затем снова подбор.
  for (let i = 0; !fromIds && i < 20; i++) {
    rematch(fits[0], 'габарит');
    const next = bestFit(pairs.filter(p => p.how === 'габарит'));
    if (next[0].rms >= fits[0].rms * 0.999) break;
    fits = next;
  }
  for (const f of fits) console.log(`  rms ${f.rms.toFixed(2)}, max ${f.max.toFixed(2)}: ${f.text}`);
  const best = fits[0];
  if (best.max <= tol || best.rms < before / 10) {
    console.log(`  СХОДЯТСЯ при ${best.reflect ? 'отражении' : 'повороте'}: ${best.text}`);
    rematch(best, 'габарит+T');
    measure(best, true);
    report('СРАВНЕНИЕ С ПРЕОБРАЗОВАНИЕМ DWG (пары по габариту подобраны заново)', 'сдвига центра');
  } else {
    console.log('  поворот и отражение в плане расхождений не объясняют');
  }
}
