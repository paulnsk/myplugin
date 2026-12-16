// Отчёт по IFC-выгрузке ProjectStudio и сравнение двух выгрузок.
// node ifc-report.js A.ifc [B.ifc] [--dump A.tsv] [--samples N]
// Проверяет: дубли GlobalId, GlobalId против свойства ModelObjectId, вид id (от AcId / нулевой / случайный),
// раскладку элементов по контейнерам; для двух файлов — совпадение GlobalId, типов, имён и контейнеров.
// Как модуль отдаёт read и idKind раннеру ifc-run.js.
'use strict';
const fs = require('fs');
const { guidToIfc } = require('./ifc-model');

const argv = process.argv.slice(2);
const option = (name, fallback) => {
  const i = argv.indexOf(name);
  if (i < 0) return fallback;
  const value = argv[i + 1];
  argv.splice(i, 2);
  return value;
};
const dumpPath = option('--dump', null);
const samples = Number(option('--samples', 15));
if (require.main === module && (argv.length < 1 || argv.length > 2)) {
  console.error('node ifc-report.js A.ifc [B.ifc] [--dump A.tsv] [--samples N]');
  process.exit(2);
}

const SPATIAL = new Set(['IFCPROJECT', 'IFCSITE', 'IFCBUILDING', 'IFCBUILDINGSTOREY', 'IFCSPACE']);
const SKIP_ROOT = /^IFC(REL|PROPERTYSET$|ELEMENTQUANTITY$)/;

// GlobalId.ToGuid: paperId | handle.low | handle.high | subId. У id от AcId handle.high == 0.
function idKind(guid) {
  if (!guid) return 'none';
  const h = guid.replace(/-/g, '').toLowerCase();
  if (/^0+$/.test(h)) return 'zero';
  return h.substr(16, 8) === '00000000' ? 'acid' : 'random';
}
const acidOf = guid => guid ? guid.replace(/-/g, '').substr(0, 16) : '';
const subIdOf = guid => guid ? Buffer.from(guid.replace(/-/g, '').substr(24, 8), 'hex').readInt32LE(0) : '';

function decode(s) {
  if (s == null) return '';
  return s.replace(/\\X2\\([0-9A-F]+)\\X0\\/g, (_, hex) => hex.match(/.{4}/g).map(x => String.fromCharCode(parseInt(x, 16))).join(''))
    .replace(/''/g, "'");
}

// Разбор аргументов STEP: строки, ссылки, списки, типизированные значения.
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

function read(path) {
  const text = fs.readFileSync(path, 'latin1');
  const entities = new Map();
  const re = /^#(\d+)\s*=\s*([A-Z0-9_]+)\((.*)\);\s*$/gm;
  const wanted = /^(IFCPROPERTYSINGLEVALUE|IFCPROPERTYSET|IFCRELDEFINESBYPROPERTIES|IFCRELCONTAINEDINSPATIALSTRUCTURE|IFCRELAGGREGATES|IFCRELNESTS)$/;
  let m;
  const roots = [];
  while ((m = re.exec(text))) {
    const [, id, type, body] = m;
    const isRoot = /^'[0-9A-Za-z_$]{22}'/.test(body);
    if (!isRoot && !wanted.test(type)) continue;
    if (type === 'IFCPROPERTYSINGLEVALUE' && !body.startsWith("'ModelObjectId'")) continue;
    const args = parseArgs(body);
    entities.set(id, { type, args });
    if (isRoot) roots.push(id);
  }
  const ref = x => typeof x === 'string' && x.startsWith('#') ? x.slice(1) : null;

  const moidByPset = new Map();
  for (const [id, e] of entities) {
    if (e.type !== 'IFCPROPERTYSET') continue;
    for (const p of e.args[4] || []) {
      const prop = entities.get(ref(p));
      if (prop && prop.type === 'IFCPROPERTYSINGLEVALUE') moidByPset.set(id, prop.args[2].a[0].s);
    }
  }
  const moid = new Map(), container = new Map(), parent = new Map();
  let emptyContainment = 0;
  for (const [, e] of entities) {
    if (e.type === 'IFCRELDEFINESBYPROPERTIES') {
      const value = moidByPset.get(ref(e.args[5]));
      if (value !== undefined) for (const o of e.args[4]) moid.set(ref(o), value);
    } else if (e.type === 'IFCRELCONTAINEDINSPATIALSTRUCTURE') {
      if (!e.args[4].length) emptyContainment++;
      for (const o of e.args[4]) container.set(ref(o), ref(e.args[5]));
    } else if (e.type === 'IFCRELAGGREGATES' || e.type === 'IFCRELNESTS') {
      for (const o of e.args[5]) parent.set(ref(o), ref(e.args[4]));
    }
  }
  const nameOf = id => { const e = entities.get(id); return e ? decode(e.args[2] && e.args[2].s) : '?'; };
  const pathCache = new Map();
  const spatialPath = id => {
    if (!id) return '';
    if (pathCache.has(id)) return pathCache.get(id);
    const e = entities.get(id);
    const p = parent.get(id);
    const own = `${e.type.replace('IFC', '')}:${nameOf(id)}`;
    const result = p ? spatialPath(p) + ' » ' + own : own;
    pathCache.set(id, result);
    return result;
  };

  const all = [], elements = [];
  for (const id of roots) {
    const e = entities.get(id);
    const item = { id, type: e.type, gid: e.args[0].s, name: nameOf(id), moid: moid.get(id) };
    all.push(item);
    if (SKIP_ROOT.test(e.type) || SPATIAL.has(e.type) || e.type.endsWith('TYPE') || e.type === 'IFCSYSTEM' || e.type === 'IFCDISTRIBUTIONSYSTEM') continue;
    let host = id, via = '';
    while (!container.has(host) && parent.has(host)) { host = parent.get(host); via = ' (вложен)'; }
    item.container = container.has(host) ? spatialPath(container.get(host)) + via : '(нет контейнера)';
    item.containerGid = container.has(host) ? entities.get(container.get(host)).args[0].s : null;
    item.kind = idKind(item.moid);
    item.gidMatches = item.moid ? guidToIfc(item.moid) === item.gid : false;
    elements.push(item);
  }
  const spatialItems = roots.filter(id => SPATIAL.has(entities.get(id).type)).map(id => ({ path: spatialPath(id), gid: entities.get(id).args[0].s }));
  return { path, all, elements, spatialItems, spatial: spatialItems.map(x => `${x.path}  {${x.gid}}`), emptyContainment };
}

module.exports = { read, idKind };
if (require.main !== module) return;

const count = (items, key) => {
  const map = new Map();
  for (const x of items) { const k = key(x); map.set(k, (map.get(k) || 0) + 1); }
  return [...map].sort((a, b) => b[1] - a[1]);
};
const print = (title, rows, limit = samples) => {
  console.log(`  ${title}: ${rows.length}`);
  for (const r of rows.slice(0, limit)) console.log('    ' + (Array.isArray(r) ? `${r[1]}\t${r[0]}` : r));
  if (rows.length > limit) console.log(`    ... ещё ${rows.length - limit}`);
};
const describe = x => `${x.type} #${x.id} gid=${x.gid} moid=${x.moid || '-'} "${x.name}" [${x.container}]`;

function report(f) {
  console.log(`\n=== ${f.path}`);
  console.log(`  корней IfcRoot: ${f.all.length}, элементов: ${f.elements.length}`);
  print('пространственная структура', f.spatial, 50);
  print('элементы по контейнерам', count(f.elements, x => x.container), 50);
  print('элементы по типам', count(f.elements, x => x.type), 50);
  print('вид ModelObjectId (acid/random/zero/none)', count(f.elements, x => x.kind));
  const dupGid = count(f.all, x => x.gid).filter(x => x[1] > 1);
  print('ДУБЛИ GlobalId', dupGid);
  const dupMoid = count(f.elements.filter(x => x.moid), x => x.moid).filter(x => x[1] > 1);
  print('дубли ModelObjectId среди элементов', dupMoid);
  print('GlobalId не равен ModelObjectId (по типам)', count(f.elements.filter(x => !x.gidMatches), x => x.type));
  const random = f.elements.filter(x => x.kind === 'random');
  print('случайные id по типам', count(random, x => x.type));
  print('случайные id по именам', count(random, x => `${x.type} "${x.name}"`));
  print('примеры случайных', random.map(describe));
  // Случайный id ставит костыль при совпадении id: показываем, у каких AcId были выданы id от того же владельца.
  const acidElements = f.elements.filter(x => x.kind === 'acid');
  const byAcid = new Map();
  for (const x of acidElements) { const k = acidOf(x.moid); (byAcid.get(k) || byAcid.set(k, []).get(k)).push(x); }
  const multi = [...byAcid].filter(([, xs]) => xs.length > 1);
  print('AcId с несколькими объектами (владелец → subId)', multi.map(([k, xs]) => `${k}: ${xs.length} шт, subId ${xs.map(x => subIdOf(x.moid)).slice(0, 8).join(',')} ; ${xs[0].type} "${xs[0].name}"`));
  print('без контейнера', f.elements.filter(x => x.container === '(нет контейнера)').map(describe));
}

function compare(a, b) {
  console.log(`\n=== СРАВНЕНИЕ\n  A: ${a.path}\n  B: ${b.path}`);
  const sb = new Map(b.spatialItems.map(x => [x.path, x.gid]));
  print('пространственные: тот же путь, другой GlobalId', a.spatialItems.filter(x => sb.has(x.path) && sb.get(x.path) !== x.gid).map(x => `${x.path}: ${x.gid} / ${sb.get(x.path)}`));
  const sbg = new Map(b.spatialItems.map(x => [x.gid, x.path]));
  print('пространственные: тот же GlobalId, другой путь', a.spatialItems.filter(x => sbg.has(x.gid) && sbg.get(x.gid) !== x.path).map(x => `${x.gid}: ${x.path} / ${sbg.get(x.gid)}`));
  const ga = new Map(a.elements.map(x => [x.gid, x])), gb = new Map(b.elements.map(x => [x.gid, x]));
  const onlyA = a.elements.filter(x => !gb.has(x.gid)), onlyB = b.elements.filter(x => !ga.has(x.gid));
  const both = a.elements.filter(x => gb.has(x.gid));
  console.log(`  общих GlobalId: ${both.length}`);
  print('только в A (по видам id)', count(onlyA, x => `${x.kind} ${x.type}`));
  print('только в B (по видам id)', count(onlyB, x => `${x.kind} ${x.type}`));
  print('только в A, не случайные', onlyA.filter(x => x.kind !== 'random').map(describe));
  print('только в B, не случайные', onlyB.filter(x => x.kind !== 'random').map(describe));
  const diff = (field) => both.filter(x => x[field] !== gb.get(x.gid)[field]).map(x => `${describe(x)}\n      B: ${gb.get(x.gid)[field]}`);
  print('тот же GlobalId, другой тип', diff('type'));
  print('тот же GlobalId, другое имя', diff('name'));
  print('тот же GlobalId, другой контейнер', diff('container'));
  print('переходы контейнеров A → B', count(both.filter(x => x.container !== gb.get(x.gid).container), x => `${x.container}  →  ${gb.get(x.gid).container}`));
}

const files = argv.map(read);
files.forEach(report);
if (files.length === 2) compare(files[0], files[1]);
if (dumpPath) {
  const lines = ['id\ttype\tgid\tmoid\tkind\tgidMatches\tcontainer\tname'];
  for (const x of files[0].elements) lines.push([x.id, x.type, x.gid, x.moid || '', x.kind, x.gidMatches, x.container, x.name].join('\t'));
  fs.writeFileSync(dumpPath, lines.join('\n'), 'utf8');
  console.log(`\nдамп: ${dumpPath}`);
}
