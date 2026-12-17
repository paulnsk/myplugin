// Проверки результатов прогона ifc-run.js по manifest.json проектов и отчёт report.md/report.json.
// Статусы: PASS; FAIL; KNOWN — отличие совпало с известным (причина в тексте); INFO — для сведения.
'use strict';
const fs = require('fs');
const path = require('path');
const model = require('./ifc-model');
const report = require('./ifc-report');
const { add, sub, mul, dot, len } = model;

// Каналы СКС: отрезки одной трубы с одним SubId → случайные id; первое построение модели пересоздаёт каналы вертикальных участков.
const CABLE_CARRIER = /^IFCCABLECARRIER/;
const FITTING = /FITTING$/;
const SEGMENT = /SEGMENT$/;
const EMPTY_NODE = /нет объектов/i;
const STUB_SIZE = 40;
const SAMPLES = 10;
const ORDER = { FAIL: 3, KNOWN: 2, INFO: 1, PASS: 0 };
const worst = statuses => statuses.reduce((a, b) => (ORDER[b] > ORDER[a] ? b : a), 'PASS');

function lru(load, size) {
  const items = new Map();
  return file => {
    if (items.has(file)) { const v = items.get(file); items.delete(file); items.set(file, v); return v; }
    const v = load(file);
    items.set(file, v);
    if (items.size > size) items.delete(items.keys().next().value);
    return v;
  };
}
const ids = lru(report.read, 4);
const geometry = lru(model.read, 3);

const center = b => mul(add(b.min, b.max), 0.5);
const size = b => sub(b.max, b.min);
const maxAbs = v => Math.max(...v.map(Math.abs));
const boxDiff = (a, b) => Math.max(maxAbs(sub(a.min, b.min)), maxAbs(sub(a.max, b.max)));
const rotDiff = (a, b) => Math.max(...a.r.flatMap((c, i) => c.map((x, k) => Math.abs(x - b.r[i][k]))));
const contains = (outer, inner, tol) => inner.min.every((v, k) => v >= outer.min[k] - tol) && inner.max.every((v, k) => v <= outer.max[k] + tol);
const lastSegment = container => {
  const last = container.replace(/ \(вложен\)$/, '').split(' » ').pop();
  return last.startsWith('SITE:') ? 'SITE' : last;
};
const describe = x => `${x.type} "${x.name}" ${x.gid}`;
const tally = items => {
  const map = new Map();
  for (const k of items) map.set(k, (map.get(k) || 0) + 1);
  return [...map].sort((a, b) => b[1] - a[1]).map(([k, n]) => `${n} ${k}`);
};
const safeKey = key => key.replace(/[:\\/<>"|?*]/g, '_');

// Сравнение двух выгрузок по GlobalId: состав, тип, имя, контейнер, размещение и габарит; случайные id — по «тип+имя+габарит».
function compareFiles(aPath, bPath, tol, { container = x => x.container, spatial = true, renamedContainers = false } = {}) {
  const a = ids(aPath), b = ids(bPath);
  const gb = new Map(b.elements.map(x => [x.gid, x]));
  const ga = new Map(a.elements.map(x => [x.gid, x]));
  const differing = [];
  const note = (what, x) => differing.push({ what, x });
  for (const x of a.elements) if (x.kind !== 'random' && !gb.has(x.gid)) note('только в A', x);
  for (const x of b.elements) if (x.kind !== 'random' && !ga.has(x.gid)) note('только в B', x);
  const both = a.elements.filter(x => gb.has(x.gid));
  const forward = new Map(), backward = new Map();
  for (const x of both) {
    const y = gb.get(x.gid);
    if (x.type !== y.type) note(`тип ${y.type}`, x);
    if (x.name !== y.name) note(`имя "${y.name}"`, x);
    const ca = container(x.container), cb = container(y.container);
    const consistent = renamedContainers
      ? ca.split(":")[0] === cb.split(":")[0] && (forward.get(ca) ?? cb) === cb && (backward.get(cb) ?? ca) === ca
      : ca === cb;
    if (!consistent) note(`контейнер ${ca} → ${cb}`, x);
    else if (renamedContainers) { forward.set(ca, cb); backward.set(cb, ca); }
  }
  const ma = geometry(aPath), mb = geometry(bPath);
  let maxShift = 0;
  for (const x of both) {
    const p = ma.elements.get(x.gid), q = mb.elements.get(x.gid);
    if (!p || !q) continue;
    const shift = Math.max(len(sub(p.m.t, q.m.t)), p.box && q.box ? boxDiff(p.box, q.box) : 0);
    maxShift = Math.max(maxShift, shift);
    if (shift > tol || rotDiff(p.m, q.m) > 1e-6) note(`геометрия ${shift.toFixed(2)} мм`, x);
  }
  const round = v => v.map(c => Math.round(c / tol) * tol + 0).join(',');
  const signature = g => `${g.type} "${g.name}" ${g.box ? `${round(g.box.min)}..${round(g.box.max)}` : '-'}`;
  const random = new Map();
  const randomOf = (f, m, k) => {
    for (const x of f.elements) if (x.kind === 'random' && !(k > 0 ? gb : ga).has(x.gid)) {
      const s = signature(m.elements.get(x.gid) || x);
      const r = random.get(s) || random.set(s, { n: 0, x }).get(s);
      r.n += k;
    }
  };
  randomOf(a, ma, 1);
  randomOf(b, mb, -1);
  for (const r of random.values()) if (r.n !== 0) note(`случайный id без пары по габариту (${r.n > 0 ? 'A' : 'B'} ${Math.abs(r.n)})`, r.x);
  let spatialChanged = 0;
  if (spatial) {
    const sb = new Map(b.spatialItems.map(x => [x.path, x.gid]));
    spatialChanged = a.spatialItems.filter(x => sb.has(x.path) && sb.get(x.path) !== x.gid).length;
  }
  return { common: both.length, differing, maxShift, spatialChanged, a, b };
}

function statusOf(differing, extra = 0) {
  if (!differing.length && !extra) return 'PASS';
  return !extra && differing.every(d => CABLE_CARRIER.test(d.x.type)) ? 'KNOWN' : 'FAIL';
}

// Сравнение IFC с 3D той же иерархии по id (source.ifcId из ids.json → GlobalId).
function compare3d(ifcPath, dumpPath, mergeFittings, tol) {
  const ifc = geometry(ifcPath);
  const dump = JSON.parse(fs.readFileSync(dumpPath, 'utf8'));
  const items = [...ifc.elements.values()].filter(x => x.box);
  const paired = new Set(), missing = [], known = [], other = [];
  let pairs = 0, max = 0;
  for (const e of dump.entities) {
    if (!e.source || !e.source.ifcId || !e.extents) continue;
    const x = ifc.elements.get(model.guidToIfc(e.source.ifcId));
    if (!x || !x.box) { missing.push(`${e.handle} ${e.source.model} "${e.source.title || ''}"`); continue; }
    paired.add(x);
    pairs++;
    const d = { min: e.extents.min, max: e.extents.max };
    const diff = boxDiff(x.box, d);
    if (diff <= tol) continue;
    const text = `${describe(x)}: ${diff.toFixed(2)} мм, центр 3D−IFC (${sub(center(d), center(x.box)).map(v => v.toFixed(1)).join(', ')})`;
    if (size(x.box).every(v => Math.abs(v - STUB_SIZE) <= tol)) { known.push(`заглушка ${STUB_SIZE} мм: ${text}`); continue; }
    const y = x.m.r[1], c = center(x.box);
    const mirrored = sub(c, mul(y, 2 * dot(sub(c, x.m.t), y)));
    if (len(sub(mirrored, center(d))) <= tol && maxAbs(sub(size(d), size(x.box))) <= tol) { known.push(`зеркальный блок: ${text}`); continue; }
    if (mergeFittings && (FITTING.test(x.type) || SEGMENT.test(x.type)) && contains(d, x.box, tol)) { known.push(`mergeFittings: ${text}`); continue; }
    max = Math.max(max, diff);
    other.push(text);
  }
  const diverged = known.length + other.length;
  const unpaired = items.filter(x => !paired.has(x));
  const random = new Set(ids(ifcPath).elements.filter(e => e.kind === 'random').map(e => e.gid));
  for (const x of unpaired) {
    if (random.has(x.gid) && CABLE_CARRIER.test(x.type)) known.push(`случайный id канала, пары по id нет: ${describe(x)}`);
    else if (mergeFittings && FITTING.test(x.type)) known.push(`mergeFittings, нет в 3D: ${describe(x)}`);
    else other.push(`нет в 3D: ${describe(x)}`);
  }
  const status = other.length || missing.length ? 'FAIL' : known.length ? 'KNOWN' : 'PASS';
  return {
    status,
    numbers: { ifc: ifc.elements.size, pairs, diverged, notIn3d: unpaired.length, notInIfc: missing.length, known: known.length, other: other.length, maxOther: +max.toFixed(3), mergeFittings },
    details: [...other, ...missing.map(m => `нет в IFC: ${m}`), ...tally(known.map(k => k.split(':')[0])).map(k => `KNOWN ${k}`)]
  };
}

function analyzeProject(manifest, tol) {
  const checks = [];
  const check = (title, status, numbers = {}, details = []) => checks.push({ title, status, numbers, details: details.slice(0, SAMPLES), more: Math.max(0, details.length - SAMPLES) });
  const guard = (title, action) => {
    try { action(); } catch (e) { check(title, 'FAIL', {}, [`ошибка проверки: ${e.message}`]); }
  };
  for (const e of manifest.errors || []) check('прогон', 'FAIL', {}, [e]);

  // Ответы MCP.
  const exports = manifest.exports || [];
  const calls = [];
  for (const x of exports) {
    const name = `${x.type} ${x.key}${x.n ? ` #${x.n}` : ''}`;
    const r = x.response;
    if (x.error) { calls.push(['FAIL', `${name}: ${x.error}`]); continue; }
    const messages = (r.messages || []).join(' ');
    if (x.type !== 'old' && !r.written) { calls.push([EMPTY_NODE.test(messages) ? 'KNOWN' : 'FAIL', `${name}: файл не записан; ${messages || r.note || ''}`]); continue; }
    if (x.type === 'old' && (!r.written || typeof r.building !== 'object')) { calls.push(['FAIL', `${name}: ${typeof r.building === 'string' ? r.building : 'файл не записан'} ${messages}`]); continue; }
    if (x.type === 'old' && String(r.building.number) !== String(x.building)) calls.push(['FAIL', `${name}: выбрано здание ${r.building.number}`]);
    if (x.type === '3d' && !r.closed) calls.push(['FAIL', `${name}: 3D-чертёж не закрыт`]);
    if (x.type === '3d' && r.precheck && r.precheck.length) calls.push(['INFO', `${name}: проверка сети ${r.precheck.join(', ')}`]);
  }
  check('ответы MCP', worst(calls.map(c => c[0])), { calls: exports.length, problems: calls.filter(c => c[0] !== 'INFO').length }, calls.map(c => `${c[0]} ${c[1]}`));
  const diagnostics = [...new Set([...(manifest.rootDiagnostics || []), ...exports.flatMap(x => (x.response && x.response.diagnostics) || [])].map(d => `${d.level}: ${d.message}`))];
  if (diagnostics.length) check('диагностика иерархии', diagnostics.some(d => d.startsWith('Error')) ? 'FAIL' : 'INFO', { messages: diagnostics.length }, diagnostics);

  const ifcOf = (type, key, n) => {
    const x = exports.find(e => e.type === type && e.key === key && (n == null || e.n === n) && e.response && e.response.written);
    return x && (type === '3d' ? x.response.dumpPath : x.file);
  };

  // Каждый файл IFC.
  const files = exports.filter(x => x.type !== '3d' && x.response && x.response.written);
  const fileRows = [], fileNumbers = { files: files.length, elements: 0, duplicateGlobalId: 0, duplicateModelObjectId: 0, random: 0, globalIdNotModelObjectId: 0, withoutContainer: 0, emptyContainment: 0 };
  for (const x of files) guard(`файл ${path.basename(x.file)}`, () => {
    const f = ids(x.file);
    const dupGid = f.all.length - new Set(f.all.map(e => e.gid)).size;
    const moids = f.elements.filter(e => e.moid).map(e => e.moid);
    const dupMoid = moids.length - new Set(moids).size;
    const random = f.elements.filter(e => e.kind === 'random');
    const mismatched = f.elements.filter(e => !e.gidMatches).length;
    const orphan = f.elements.filter(e => e.container === '(нет контейнера)').length;
    Object.assign(fileNumbers, {
      elements: fileNumbers.elements + f.elements.length, duplicateGlobalId: fileNumbers.duplicateGlobalId + dupGid, duplicateModelObjectId: fileNumbers.duplicateModelObjectId + dupMoid,
      random: fileNumbers.random + random.length, globalIdNotModelObjectId: fileNumbers.globalIdNotModelObjectId + mismatched,
      withoutContainer: fileNumbers.withoutContainer + orphan, emptyContainment: fileNumbers.emptyContainment + f.emptyContainment
    });
    const name = path.basename(x.file);
    if (dupGid || dupMoid || mismatched || orphan) fileRows.push(['FAIL', `${name}: дублей GlobalId ${dupGid}, ModelObjectId ${dupMoid}, GlobalId≠ModelObjectId ${mismatched}, без контейнера ${orphan}`]);
    if (random.length) fileRows.push([random.every(e => CABLE_CARRIER.test(e.type)) ? 'KNOWN' : 'FAIL', `${name}: случайных id ${random.length} (${tally(random.map(e => e.type)).join(', ')})`]);
    if (f.emptyContainment) fileRows.push([x.type === 'old' ? 'KNOWN' : 'FAIL', `${name}: пустых IfcRelContainedInSpatialStructure ${f.emptyContainment}`]);
  });
  check('файлы IFC: дубли, случайные id, контейнеры', worst(fileRows.map(r => r[0])), fileNumbers, fileRows.map(r => `${r[0]} ${r[1]}`));

  const tops = (manifest.roots || []).map(r => r.key);
  for (const key of tops) {
    const c = (manifest.collisions || {})[key];
    if (c && !c.error && !c.summary) check(`коллизии id ${key}`, 'INFO', {}, ['ответ ifc_id_collisions до 17.12 (расчёт без выгрузки IFC) — не проверяется']);
    else if (c && !c.error) {
      // Ответ ifc_id_collisions по настоящей выгрузке IFC: части с проблемными id по типу владельца.
      const byOwner = c.summary.byOwnerType;
      check(`коллизии id ${key}`, !c.summary.problemParts ? 'PASS' : byOwner.every(x => /Canal/.test(x.ownerType)) ? 'KNOWN' : 'FAIL',
        { parts: c.summary.parts, planObjects: c.summary.planObjects, problemParts: c.summary.problemParts },
        [c.verdict, ...byOwner.map(x => `${x.ownerType}: частей ${x.parts}`)]);
    } else if (c) check(`коллизии id ${key}`, 'FAIL', {}, [c.error]);

    const n1 = ifcOf('new', key, 1), n2 = ifcOf('new', key, 2);
    if (n1 && n2) guard(`new1 = new2 ${key}`, () => {
      const r = compareFiles(n1, n2, tol);
      check(`new1 = new2 ${key}`, statusOf(r.differing, r.spatialChanged), { common: r.common, differing: r.differing.length, spatialGlobalIdChanged: r.spatialChanged, maxShift: +r.maxShift.toFixed(3) },
        r.differing.map(d => `${d.what}: ${describe(d.x)}`));
    });
    if (key.startsWith('Territory:') && n1) guard(`площадка ${key}`, () => {
      const id = key.slice('Territory:'.length);
      const sites = ids(n1).spatialItems.map(s => s.path.split(' » ').pop()).filter(s => s.startsWith('SITE:')).map(s => s.slice(5));
      check(`площадка ${key}`, sites.some(s => s === id || s.startsWith(`${id} - `)) ? 'PASS' : 'FAIL', { sites: sites.length }, [`IFCSITE: ${sites.join(', ')}`]);
    });
  }

  const olds = exports.filter(x => x.type === 'old' && x.n === 1);
  for (const o of olds) {
    const o2 = ifcOf('old', o.key, 2), o1 = ifcOf('old', o.key, 1), n1 = ifcOf('new', o.key, 1);
    if (o1 && o2) guard(`old1 = old2 ${o.key}`, () => {
      const r = compareFiles(o1, o2, tol);
      check(`old1 = old2 ${o.key}`, statusOf(r.differing), { common: r.common, differing: r.differing.length, spatialGlobalIdChanged: r.spatialChanged },
        [...r.differing.map(d => `${d.what}: ${describe(d.x)}`), ...(r.spatialChanged ? [`KNOWN пространственные GlobalId старой выгрузки случайные: ${r.spatialChanged}`] : [])]);
    });
    if (o1 && n1) guard(`old = new ${o.key}`, () => {
      const r = compareFiles(o1, n1, tol, { container: lastSegment, spatial: false, renamedContainers: true });
      const placements = spatialPlacements(o1, n1, tol);
      check(`old = new ${o.key}`, statusOf(r.differing), { old: r.a.elements.length, new: r.b.elements.length, common: r.common, differing: r.differing.length, maxShift: +r.maxShift.toFixed(3) },
        [...r.differing.map(d => `${d.what}: ${describe(d.x)}`), ...placements.map(p => `INFO размещение ${p}`)]);
    });
  }

  const topOf = new Map();
  const walk = (node, top) => { topOf.set(node.key, top); for (const c of node.children || []) walk(c, top); };
  for (const r of manifest.roots || []) walk(r, r.key);
  for (const key of tops) {
    const top = ifcOf('new', key, 1);
    const inner = exports.filter(x => x.type === 'new' && x.n === 1 && topOf.get(x.key) === key && x.key !== key);
    for (const x of inner) {
      const file = ifcOf('new', x.key, 1);
      if (!top || !file) continue;
      guard(`охват ${x.key} ⊂ ${key}`, () => {
        const a = ids(file), b = ids(top);
        const gb = new Map(b.elements.map(e => [e.gid, e]));
        const differing = [];
        for (const e of a.elements) {
          const y = gb.get(e.gid);
          if (!y) { if (e.kind !== 'random') differing.push({ what: 'нет в корне', x: e }); continue; }
          if (e.type !== y.type || e.name !== y.name) differing.push({ what: 'тип/имя', x: e });
          else if (lastSegment(e.container) !== lastSegment(y.container)) differing.push({ what: `контейнер ${lastSegment(e.container)} → ${lastSegment(y.container)}`, x: e });
        }
        const offsets = storeyOffsets(file, top, tol, x.key.startsWith('Floor:'));
        const status = worst([statusOf(differing), offsets.status]);
        check(`охват ${x.key} ⊂ ${key}`, status, { elements: a.elements.length, differing: differing.length, storeyElements: offsets.n, maxStoreyOffset: +offsets.max.toFixed(3) },
          [...differing.map(d => `${d.what}: ${describe(d.x)}`), ...offsets.details]);
      });
    }
  }

  for (const x of exports.filter(e => e.type === '3d' && e.response && e.response.written)) {
    const ifc = ifcOf('new', x.key, 1);
    if (!ifc) continue;
    guard(`IFC = 3D ${x.key}`, () => {
      const r = compare3d(ifc, x.response.dumpPath, x.response.mergeFittings, tol);
      check(`IFC = 3D ${x.key}`, r.status, r.numbers, r.details);
    });
  }

  return { name: manifest.name, kind: manifest.kind, scene: manifest.scene, directory: manifest.directory, status: worst(checks.map(c => (c.status === 'INFO' ? 'PASS' : c.status))), checks };
}

// Точки пространственных элементов с одинаковым путём: старая и новая выгрузки ставят этажи по-разному (фикс точки этажа).
function spatialPlacements(aPath, bPath, tol) {
  const a = ids(aPath), b = ids(bPath), ma = geometry(aPath), mb = geometry(bPath);
  const pb = new Map(b.spatialItems.map(s => [s.path.split(' » ').slice(2).join(' » '), s.gid]));
  const result = [];
  for (const s of a.spatialItems) {
    const k = s.path.split(' » ').slice(2).join(' » ');
    const p = ma.spatial.get(s.gid), q = mb.spatial.get(pb.get(k));
    if (!k || !p || !q || !p.m || !q.m) continue;
    if (len(sub(p.m.t, q.m.t)) > tol) result.push(`${k}: (${p.m.t.map(v => v.toFixed(0))}) → (${q.m.t.map(v => v.toFixed(0))})`);
  }
  return result;
}

// Вектор «точка этажа → центр габарита» общих объектов одного этажа в двух охватах. Корень-этаж теряет поворот маркера здания:
// тогда векторы повёрнуты, но длины равны — известно.
function storeyOffsets(aPath, bPath, tol, floorRoot) {
  const a = ids(aPath), b = ids(bPath), ma = geometry(aPath), mb = geometry(bPath);
  const gb = new Map(b.elements.map(e => [e.gid, e]));
  let n = 0, max = 0, maxLength = 0;
  for (const e of a.elements) {
    const y = gb.get(e.gid);
    if (!y || !e.containerGid || e.containerGid !== y.containerGid) continue;
    const sa = ma.spatial.get(e.containerGid), sb = mb.spatial.get(y.containerGid);
    const p = ma.elements.get(e.gid), q = mb.elements.get(e.gid);
    if (!sa || !sb || sa.type !== 'IFCBUILDINGSTOREY' || !p || !q || !p.box || !q.box) continue;
    const va = sub(center(p.box), sa.m.t), vb = sub(center(q.box), sb.m.t);
    max = Math.max(max, len(sub(va, vb)));
    maxLength = Math.max(maxLength, Math.abs(len(va) - len(vb)));
    n++;
  }
  if (max <= tol) return { n, max, status: 'PASS', details: [] };
  const rotated = maxLength <= tol && floorRoot;
  return { n, max, status: rotated ? 'KNOWN' : 'FAIL', details: [`${rotated ? 'KNOWN корень-этаж без поворота здания: ' : ''}вектор «этаж → объект» расходится до ${max.toFixed(2)} мм, длина до ${maxLength.toFixed(2)} мм`] };
}

function analyzeRun(runDir, tol, meta = {}) {
  const manifests = findManifests(runDir).map(f => JSON.parse(fs.readFileSync(f, 'utf8')));
  const projects = manifests.map(m => { console.log(`анализ: ${m.name}`); return analyzeProject(m, tol); });
  const all = projects.flatMap(p => p.checks);
  const counts = s => all.filter(c => c.status === s).length;
  const result = { ...meta, runDir, tolerance: tol, analyzed: new Date().toISOString(), status: worst(projects.map(p => p.status)),
    counts: { PASS: counts('PASS'), KNOWN: counts('KNOWN'), FAIL: counts('FAIL'), INFO: counts('INFO') }, projects };
  fs.writeFileSync(path.join(runDir, 'report.json'), JSON.stringify(result, null, 1), 'utf8');
  fs.writeFileSync(path.join(runDir, 'report.md'), markdown(result), 'utf8');
  return result;
}

function findManifests(dir, depth = 0) {
  const found = [];
  for (const e of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, e.name);
    if (e.isFile() && e.name === 'manifest.json') found.push(full);
    else if (e.isDirectory() && e.name !== 'proj' && depth < 3) found.push(...findManifests(full, depth + 1));
  }
  return found.sort();
}

function markdown(r) {
  const numbers = n => Object.entries(n).map(([k, v]) => `${k} ${v}`).join(', ');
  const lines = [`# Прогон IFC/3D${r.product ? `: ${r.product}` : ''}`, '',
    `Итог: **${r.status}** — PASS ${r.counts.PASS}, KNOWN ${r.counts.KNOWN}, FAIL ${r.counts.FAIL}, INFO ${r.counts.INFO}. Допуск ${r.tolerance} мм. Папка: ${r.runDir}`, '',
    '| Проект | Итог | PASS | KNOWN | FAIL |', '|---|---|---|---|---|'];
  for (const p of r.projects) {
    const c = s => p.checks.filter(x => x.status === s).length;
    lines.push(`| ${p.name} | ${p.status} | ${c('PASS')} | ${c('KNOWN')} | ${c('FAIL')} |`);
  }
  for (const p of r.projects) {
    lines.push('', `## ${p.name} (${p.kind}) — ${p.status}`, '', '| Проверка | Итог | Числа |', '|---|---|---|');
    for (const c of p.checks) lines.push(`| ${c.title} | ${c.status} | ${numbers(c.numbers)} |`);
    const notes = p.checks.filter(c => c.status !== 'PASS' && c.details.length);
    if (notes.length) lines.push('', 'Отличия:');
    for (const c of notes) {
      lines.push(`- ${c.title} — ${c.status}`);
      for (const d of c.details) lines.push(`  - ${d}`);
      if (c.more) lines.push(`  - … ещё ${c.more} (report.json — первые ${SAMPLES})`);
    }
  }
  return lines.join('\n') + '\n';
}

module.exports = { analyzeRun, analyzeProject, safeKey };
