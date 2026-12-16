// Общий разбор IFC для ifc-geometry.js, ifc-report.js и ifc-vs-3d.js: элементы с абсолютным размещением и мировым AABB,
// пространственные элементы, перевод Guid в IFC GlobalId.
'use strict';
const fs = require('fs');

const ALPHABET = '0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$';

const SPATIAL = new Set(['IFCPROJECT', 'IFCSITE', 'IFCBUILDING', 'IFCBUILDINGSTOREY', 'IFCSPACE']);
const SKIP_ROOT = /^IFC(REL|PROPERTY|ELEMENTQUANTITY$)/; // PROPERTY: IfcPropertySingleValue с именем из 22 символов похоже на GlobalId
// Узлы, через которые собираем точки «как есть» (поверхностные/граневые модели, полилинии).
const POINT_CONTAINERS = new Set(['IFCFACEBASEDSURFACEMODEL', 'IFCSHELLBASEDSURFACEMODEL', 'IFCFACETEDBREP', 'IFCCONNECTEDFACESET',
  'IFCCLOSEDSHELL', 'IFCOPENSHELL', 'IFCFACE', 'IFCFACEBOUND', 'IFCFACEOUTERBOUND', 'IFCPOLYLOOP', 'IFCPOLYLINE', 'IFCCARTESIANPOINT']);

function decode(s) {
  if (s == null) return '';
  return s.replace(/\\X2\\([0-9A-F]+)\\X0\\/g, (_, hex) => hex.match(/.{4}/g).map(x => String.fromCharCode(parseInt(x, 16))).join(''))
    .replace(/''/g, "'");
}

// Разбор аргументов STEP (как в ifc-report.js): строки, ссылки, списки, типизированные значения.
function parseArgs(text) {
  let i = 0;
  function value() {
    while (text[i] === ' ') i++;
    const c = text[i];
    if (c === "'") {
      let s = '';
      i++;
      for (;;) {
        if (text[i] === "'") { if (text[i + 1] === "'") { s += "''"; i += 2; continue; } i++; break; }
        s += text[i++];
      }
      return { s };
    }
    if (c === '(') { i++; const list = []; while (text[i] !== ')') { list.push(value()); if (text[i] === ',') i++; } i++; return list; }
    let start = i;
    while (i < text.length && !',()'.includes(text[i])) i++;
    const token = text.slice(start, i).trim();
    if (text[i] === '(') { i++; const inner = []; while (text[i] !== ')') { inner.push(value()); if (text[i] === ',') i++; } i++; return { t: token, a: inner }; }
    return token;
  }
  const result = [];
  while (i < text.length) { result.push(value()); if (text[i] === ',') i++; else break; }
  return result;
}

// --- векторная математика; матрица 3x4: {r: [x, y, z] столбцы-оси, t} ---
const add = (a, b) => [a[0] + b[0], a[1] + b[1], a[2] + b[2]];
const sub = (a, b) => [a[0] - b[0], a[1] - b[1], a[2] - b[2]];
const mul = (a, k) => [a[0] * k, a[1] * k, a[2] * k];
const dot = (a, b) => a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
const cross = (a, b) => [a[1] * b[2] - a[2] * b[1], a[2] * b[0] - a[0] * b[2], a[0] * b[1] - a[1] * b[0]];
const len = a => Math.sqrt(dot(a, a));
const norm = a => { const l = len(a); return l ? mul(a, 1 / l) : a; };
const IDENTITY = { r: [[1, 0, 0], [0, 1, 0], [0, 0, 1]], t: [0, 0, 0] };
const applyDir = (m, v) => add(add(mul(m.r[0], v[0]), mul(m.r[1], v[1])), mul(m.r[2], v[2]));
const apply = (m, p) => add(applyDir(m, p), m.t);
const compose = (outer, inner) => ({ r: inner.r.map(c => applyDir(outer, c)), t: apply(outer, inner.t) });
const fromAxes = (origin, z, xRef) => {
  z = norm(z);
  let x = sub(xRef, mul(z, dot(xRef, z)));
  if (len(x) < 1e-12) x = Math.abs(z[0]) < 0.9 ? cross([0, 1, 0], z) : cross(z, [0, 0, 1]);
  x = norm(x);
  return { r: [x, cross(z, x), z], t: origin };
};
// Поворот точки p вокруг оси (o, u) на угол a (формула Родрига).
const rotate = (p, o, u, a) => {
  const v = sub(p, o), c = Math.cos(a), s = Math.sin(a);
  return add(o, add(add(mul(v, c), mul(cross(u, v), s)), mul(u, dot(u, v) * (1 - c))));
};

function read(path) {
  const text = fs.readFileSync(path, 'latin1');
  const raw = new Map();
  const re = /^#(\d+)\s*=\s*([A-Z0-9_]+)\((.*)\);\s*$/gm;
  let m;
  const roots = [];
  while ((m = re.exec(text))) {
    raw.set(m[1], { type: m[2], body: m[3] });
    if (/^'[0-9A-Za-z_$]{22}'/.test(m[3])) roots.push(m[1]);
  }
  const ent = id => {
    const e = raw.get(id);
    if (!e) return null;
    if (!e.args) e.args = parseArgs(e.body);
    return e;
  };
  const ref = x => typeof x === 'string' && x.startsWith('#') ? x.slice(1) : null;
  const num = x => Number(x);
  const point = id => { const e = ent(id); const c = e.args[0].map(num); return [c[0], c[1], c[2] || 0]; };
  const direction = id => { const e = ent(id); const c = e.args[0].map(num); return [c[0], c[1], c[2] || 0]; };

  const axis3 = id => {
    if (!id) return IDENTITY;
    const e = ent(id);
    if (e.type === 'IFCAXIS2PLACEMENT2D') {
      const o = point(ref(e.args[0]));
      const x = ref(e.args[1]) ? direction(ref(e.args[1])) : [1, 0, 0];
      return fromAxes(o, [0, 0, 1], x);
    }
    const o = point(ref(e.args[0]));
    const z = ref(e.args[1]) ? direction(ref(e.args[1])) : [0, 0, 1];
    const x = ref(e.args[2]) ? direction(ref(e.args[2])) : [1, 0, 0];
    return fromAxes(o, z, x);
  };
  const placementCache = new Map();
  const placement = id => {
    if (!id) return IDENTITY;
    if (placementCache.has(id)) return placementCache.get(id);
    const e = ent(id);
    if (e.type !== 'IFCLOCALPLACEMENT') throw new Error(`размещение #${id} типа ${e.type} не поддерживается`);
    const result = compose(placement(ref(e.args[0])), axis3(ref(e.args[1])));
    placementCache.set(id, result);
    return result;
  };

  const unhandled = new Map();
  const note = type => unhandled.set(type, (unhandled.get(type) || 0) + 1);

  // Точки контура профиля в его плоскости (z = 0), уже с учётом Position профиля.
  const profilePoints = id => {
    const e = ent(id);
    const pos = ref(e.args[2]) ? axis3(ref(e.args[2])) : IDENTITY;
    let local;
    switch (e.type) {
      case 'IFCCIRCLEPROFILEDEF': { const r = num(e.args[3]); local = Array.from({ length: 64 }, (_, k) => [r * Math.cos(k * Math.PI / 32), r * Math.sin(k * Math.PI / 32), 0]); break; }
      case 'IFCRECTANGLEPROFILEDEF': { const x = num(e.args[3]) / 2, y = num(e.args[4]) / 2; local = [[-x, -y, 0], [x, -y, 0], [x, y, 0], [-x, y, 0]]; break; }
      case 'IFCARBITRARYCLOSEDPROFILEDEF': {
        const curve = ent(ref(e.args[2]));
        if (curve.type !== 'IFCPOLYLINE') { note(`профиль ${e.type}/${curve.type}`); return []; }
        return curve.args[0].map(p => point(ref(p)));
      }
      default: note(`профиль ${e.type}`); return [];
    }
    return local.map(p => apply(pos, p));
  };

  // Собирает точки элемента представления в системе координат объекта.
  function itemPoints(id, out) {
    const e = ent(id);
    switch (e.type) {
      case 'IFCEXTRUDEDAREASOLID': {
        const pos = axis3(ref(e.args[1]));
        const shift = mul(norm(direction(ref(e.args[2]))), num(e.args[3]));
        for (const p of profilePoints(ref(e.args[0]))) { out.push(apply(pos, p)); out.push(apply(pos, add(p, shift))); }
        return;
      }
      case 'IFCREVOLVEDAREASOLID': {
        const pos = axis3(ref(e.args[1]));
        const ax = ent(ref(e.args[2]));
        const o = point(ref(ax.args[0]));
        const u = norm(ref(ax.args[1]) ? direction(ref(ax.args[1])) : [0, 0, 1]);
        const angle = num(e.args[3]), steps = 32;
        for (const p of profilePoints(ref(e.args[0])))
          for (let k = 0; k <= steps; k++) out.push(apply(pos, rotate(p, o, u, angle * k / steps)));
        return;
      }
      default: {
        if (!POINT_CONTAINERS.has(e.type)) { note(e.type); return; }
        if (e.type === 'IFCCARTESIANPOINT') { out.push(point(id)); return; }
        const walk = v => { if (Array.isArray(v)) v.forEach(walk); else if (ref(v)) itemPoints(ref(v), out); };
        walk(e.args);
      }
    }
  }

  const bbox = (shapeId, m) => {
    const pts = [];
    for (const repId of ent(shapeId).args[2].map(ref)) {
      const rep = ent(repId);
      if (rep.type !== 'IFCSHAPEREPRESENTATION') { note(rep.type); continue; }
      for (const item of rep.args[3].map(ref)) itemPoints(item, pts);
    }
    if (!pts.length) return null;
    const min = [Infinity, Infinity, Infinity], max = [-Infinity, -Infinity, -Infinity];
    for (const p of pts) {
      const w = apply(m, p);
      for (let k = 0; k < 3; k++) { if (w[k] < min[k]) min[k] = w[k]; if (w[k] > max[k]) max[k] = w[k]; }
    }
    return { min, max };
  };

  const elements = new Map(), spatial = new Map();
  let noShape = 0;
  for (const id of roots) {
    const e = ent(id);
    const isSpatial = SPATIAL.has(e.type);
    if (SKIP_ROOT.test(e.type) || e.type.endsWith('TYPE') || e.type === 'IFCSYSTEM' || e.type === 'IFCDISTRIBUTIONSYSTEM') continue;
    const item = { id, type: e.type, gid: e.args[0].s, name: decode(e.args[2] && e.args[2].s) };
    if (e.type !== 'IFCPROJECT') item.m = placement(ref(e.args[5]));
    if (isSpatial) { spatial.set(item.gid, item); continue; }
    const shape = ref(e.args[6]);
    if (shape) item.box = bbox(shape, item.m); else noShape++;
    elements.set(item.gid, item);
  }
  return { path, elements, spatial, unhandled, noShape };
}

// Как Xbim IfcGloballyUniqueId.ConvertToBase64.
function guidToIfc(guid) {
  const h = guid.replace(/-/g, '');
  if (h.length !== 32) return null;
  const b = Buffer.from(h, 'hex');
  // Guid.ToByteArray: первые три группы little-endian.
  const bytes = Buffer.from([b[3], b[2], b[1], b[0], b[5], b[4], b[7], b[6], ...b.subarray(8)]);
  const u32 = bytes.readUInt32LE(0), u16a = bytes.readUInt16LE(4), u16b = bytes.readUInt16LE(6);
  const nums = [
    Math.floor(u32 / 16777216), u32 % 16777216,
    u16a * 256 + Math.floor(u16b / 256),
    (u16b % 256) * 65536 + bytes[8] * 256 + bytes[9],
    bytes[10] * 65536 + bytes[11] * 256 + bytes[12],
    bytes[13] * 65536 + bytes[14] * 256 + bytes[15],
  ];
  let out = '';
  nums.forEach((n, i) => {
    const digits = i === 0 ? 2 : 4;
    let s = '';
    for (let k = 0; k < digits; k++) { s = ALPHABET[n % 64] + s; n = Math.floor(n / 64); }
    out += s;
  });
  return out;
}

module.exports = { read, decode, parseArgs, guidToIfc, add, sub, mul, dot, cross, len, norm, apply, applyDir, compose, IDENTITY };
