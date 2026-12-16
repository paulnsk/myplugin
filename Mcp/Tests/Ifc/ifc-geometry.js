// Сравнение геометрии двух IFC-выгрузок по GlobalId.
// node ifc-geometry.js A.ifc B.ifc [--tol 0.5] [--top 20]
// Для каждого элемента (не пространственного, не rel/pset/type/system) считает абсолютное размещение
// (цепочка IFCLOCALPLACEMENT) и мировой AABB геометрии из Representation. Неразобранные типы представления
// считаются и выводятся. Отдельно сравниваются размещения пространственных элементов.
'use strict';
const { read, add, sub, mul, len } = require('./ifc-model');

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
  console.error('node ifc-geometry.js A.ifc B.ifc [--tol 0.5] [--top 20]');
  process.exit(2);
}

const fmt = v => v.map(x => x.toFixed(2)).join(', ');
const rotDiff = (a, b) => Math.max(...a.r.flatMap((c, i) => c.map((x, k) => Math.abs(x - b.r[i][k]))));
const describe = x => `${x.type.replace('IFC', '')} #${x.id} "${x.name}"`;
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
const roundVec = v => fmt(v.map(x => Math.round(x / tol) * tol + 0));

const [a, b] = argv.map(read);
console.log(`A: ${a.path}\nB: ${b.path}\nдопуск ${tol} мм`);
for (const f of [a, b]) {
  const withBox = [...f.elements.values()].filter(x => x.box).length;
  console.log(`\n=== ${f.path}: элементов ${f.elements.size}, с габаритом ${withBox}, без Representation ${f.noShape}, пространственных ${f.spatial.size}`);
  print('НЕРАЗОБРАННЫЕ типы представления (вхождений)', [...f.unhandled]);
}

const both = [...a.elements.values()].filter(x => b.elements.has(x.gid));
const onlyA = [...a.elements.values()].filter(x => !b.elements.has(x.gid));
const onlyB = [...b.elements.values()].filter(x => !a.elements.has(x.gid));
console.log(`\n=== СОПОСТАВЛЕНИЕ ЭЛЕМЕНТОВ\n  сопоставлено по GlobalId: ${both.length}`);
print('только в A (по типам)', count(onlyA, x => x.type));
print('только в B (по типам)', count(onlyB, x => x.type));
// Несопоставленные (случайные id) сравниваем как мультимножества «тип, имя, габарит с точностью до допуска».
const signature = x => `${x.type} "${x.name}" ${x.box ? `[${roundVec(x.box.min)}]..[${roundVec(x.box.max)}]` : 'без габарита'}`;
const unmatched = new Map();
for (const x of onlyA) unmatched.set(signature(x), (unmatched.get(signature(x)) || 0) + 1);
for (const x of onlyB) unmatched.set(signature(x), (unmatched.get(signature(x)) || 0) - 1);
print('несопоставленные: тип+имя+габарит без пары (A−B)', [...unmatched].filter(([, n]) => n !== 0));

const placementDiffs = [], boxDiffs = [], boxMissing = [];
let maxPlacement = 0, maxRotation = 0, maxBox = 0;
for (const x of both) {
  const y = b.elements.get(x.gid);
  const dt = sub(y.m.t, x.m.t), dr = rotDiff(x.m, y.m);
  maxPlacement = Math.max(maxPlacement, len(dt)); maxRotation = Math.max(maxRotation, dr);
  if (len(dt) > tol || dr > 1e-6) placementDiffs.push({ x, dt, d: len(dt), dr });
  if (!x.box || !y.box) { if (!!x.box !== !!y.box) boxMissing.push(x); continue; }
  const dMin = sub(y.box.min, x.box.min), dMax = sub(y.box.max, x.box.max);
  const d = Math.max(...dMin.map(Math.abs), ...dMax.map(Math.abs));
  maxBox = Math.max(maxBox, d);
  if (d > tol) boxDiffs.push({ x, d, dMin, dMax, dc: mul(add(dMin, dMax), 0.5), a: x.box, b: y.box });
}
console.log(`\n=== РАЗМЕЩЕНИЕ (сдвиг > ${tol} мм или поворот > 1e-6); максимум среди сопоставленных: сдвиг ${maxPlacement.toExponential(2)}, поворот ${maxRotation.toExponential(2)}`);
print('расходится', placementDiffs.sort((p, q) => q.d - p.d || q.dr - p.dr)
  .map(p => `${describe(p.x)}: сдвиг ${p.d.toFixed(2)} (${fmt(p.dt)}), поворот ${p.dr.toExponential(2)}`));
print('сводка векторов сдвига (округлено до допуска)', count(placementDiffs, p => roundVec(p.dt)));
console.log(`\n=== ГАБАРИТ (AABB в мировых координатах, отклонение граней > ${tol} мм); максимум ${maxBox.toExponential(2)}`);
print('габарит есть только в одном файле', boxMissing.map(describe));
print('расходится', boxDiffs.sort((p, q) => q.d - p.d)
  .map(p => `${describe(p.x)}: ${p.d.toFixed(2)}; сдвиг центра (${fmt(p.dc)}); A [${fmt(p.a.min)}]..[${fmt(p.a.max)}] B [${fmt(p.b.min)}]..[${fmt(p.b.max)}]`));
print('сводка сдвигов центра (округлено до допуска)', count(boxDiffs, p => roundVec(p.dc)));
print('сводка по типам', count(boxDiffs, p => p.x.type));

console.log('\n=== ПРОСТРАНСТВЕННЫЕ ЭЛЕМЕНТЫ (абсолютное размещение; сопоставление по GlobalId, иначе по типу и имени)');
const spatialRows = [], usedB = new Set();
const show = m => m ? `t(${fmt(m.t)}) x(${fmt(m.r[0])}) z(${fmt(m.r[2])})` : '-';
for (const x of a.spatial.values()) {
  let y = b.spatial.get(x.gid), how = 'gid';
  if (!y) {
    y = [...b.spatial.values()].find(z => !usedB.has(z.gid) && !a.spatial.has(z.gid) && z.type === x.type && z.name === x.name);
    how = 'имя';
  }
  if (!y) { spatialRows.push(`${describe(x)}: только в A, ${show(x.m)}`); continue; }
  usedB.add(y.gid);
  const same = !x.m || (len(sub(x.m.t, y.m.t)) <= tol && rotDiff(x.m, y.m) <= 1e-6);
  spatialRows.push(`${same ? 'совпадает ' : 'РАЗЛИЧИЕ  '}[${how}] ${describe(x)}: A ${show(x.m)}${same ? '' : ` | B ${show(y.m)}`}`);
}
for (const y of b.spatial.values()) if (!usedB.has(y.gid)) spatialRows.push(`${describe(y)}: только в B, ${show(y.m)}`);
print('пространственные', spatialRows, 1000);
