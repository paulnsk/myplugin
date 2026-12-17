// PSA-12986: id объектов модели в настоящей выгрузке IFC по сценам коллизий — HTML-отчёт и сравнение было/стало.
//   node id-report.js run heating|electro [--before <старый.json>] [--out <каталог прогонов>] [--url <MCP>] [--config <json>]
//     генерирует сцены продукта через MCP (test_scene_generate), берёт ifc_id_collisions {all: true}, пишет model-object-ids.json и .html;
//   node id-report.js html <отчёт.json> [--before <старый.json>]
//     HTML по готовому JSON — от run или от команд CW_HIERARCHY_TEST_GENERATE_PSA12986_* / CW_IFC_MODEL_OBJECT_IDS (JSON рядом с проектом).
// Было/стало: части сопоставляются по сцене, узлу выгрузки, объекту плана (тип, имя, порядковый номер) и части (классы, SubId, порядковый номер);
// сами id сравнивать нельзя — каждая генерация сцены даёт новые AcId.
'use strict';
const fs = require('fs');
const os = require('os');
const path = require('path');
const { callTool } = require('./mcp-client');

const PRODUCTS = {
  heating: { application: 'Heating', scenes: ['psa12986_bypass', 'psa12986_radiator'] },
  electro: { application: 'Electrica', scenes: ['psa12986_canal'] }
};

function parseArgs(argv) {
  const options = { _: [] };
  for (let i = 0; i < argv.length; i++) {
    if (argv[i].startsWith('--')) options[argv[i].slice(2)] = argv[++i];
    else options._.push(argv[i]);
  }
  return options;
}

const readJson = file => JSON.parse(fs.readFileSync(file, 'utf8').replace(/^﻿/, ''));
const stamp = () => { const d = new Date(); return new Date(d - d.getTimezoneOffset() * 60000).toISOString().slice(0, 19).replace(/[-:]/g, '').replace('T', '-'); };

async function run(productName, options) {
  const product = PRODUCTS[productName];
  const config = fs.existsSync(options.config || '') ? readJson(options.config) : fs.existsSync(path.join(__dirname, 'ifc-run.config.json')) ? readJson(path.join(__dirname, 'ifc-run.config.json')) : {};
  const url = options.url || config.url || 'http://127.0.0.1:19426/mcp/';
  const runDir = path.join(options.out || config.runsDirectory || path.join(os.tmpdir(), 'ifc-mcp-runs'), `ids-${productName}-${stamp()}`);
  const mcp = (name, args = {}) => {
    console.log(`→ ${name} ${JSON.stringify(args)}`);
    return callTool(url, name, args, { onBusy: m => console.log(`  ждём: ${m} (если в nanoCAD открыто окно — закройте его)`) });
  };
  const context = await mcp('app_context');
  if (context.product !== product.application) throw new Error(`Запущен продукт ${context.product}, для ${productName} нужен ${product.application}.`);
  if (context.workspacePath) throw new Error(`Открыт рабочий набор ${context.workspacePath}. Закройте его вручную.`);
  fs.mkdirSync(runDir, { recursive: true });
  const result = { created: new Date().toISOString(), product: productName, scenes: [] };
  for (const scene of product.scenes) {
    const record = { scene };
    try {
      const generated = await mcp('test_scene_generate', { scene, directory: path.join(runDir, scene) });
      record.project = generated.workspacePath;
      if (!generated.created) throw new Error('Сцена не создана: ' + generated.log.join(' | '));
      record.report = await mcp('ifc_id_collisions', { all: true });
    } catch (e) {
      if (e.busy) throw e;
      record.error = e.message;
      console.log(`  ОШИБКА: ${e.message}`);
    }
    result.scenes.push(record);
    if ((await mcp('app_context')).workspacePath) await mcp('project_close');
  }
  const file = path.join(runDir, 'model-object-ids.json');
  fs.writeFileSync(file, JSON.stringify(result, null, 1), 'utf8');
  return file;
}

// Части сцены с ключом для сравнения было/стало: fn(объект плана, часть, номер части в объекте, ключ).
function eachPart(scene, fn) {
  const planCount = new Map();
  for (const object of (scene.report && scene.report.objects) || []) {
    const planKey = `${object.type}|${object.title}`;
    planCount.set(planKey, (planCount.get(planKey) || 0) + 1);
    const partCount = new Map();
    object.parts.forEach((part, i) => {
      const kind = `${part.export}|${part.model}|${part.properties}|${part.subId}`;
      partCount.set(kind, (partCount.get(kind) || 0) + 1);
      fn(object, part, i, `${scene.scene}|${planKey}|${planCount.get(planKey)}|${kind}|${partCount.get(kind)}`);
    });
  }
}

function keyed(report) {
  const parts = new Map();
  for (const scene of report.scenes || []) eachPart(scene, (object, part, i, key) => parts.set(key, part));
  return parts;
}

const esc = s => String(s == null ? '' : s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const state = part => part.problems.length ? part.problems.join(', ') : 'нет';
const numberOf = part => part.number == null ? '—' : part.number;

function html(report, before, title) {
  const old = before ? keyed(before) : null;
  const rows = [];
  for (const scene of report.scenes || []) {
    const r = scene.report;
    const oldScene = before && (before.scenes || []).find(x => x.scene === scene.scene);
    rows.push(`<h2>${esc(scene.scene)}</h2><p class="project">${esc(scene.project)}</p>`);
    if (!r) { rows.push(`<p class="bad">${esc(scene.error)}</p>`); continue; }
    rows.push(`<p class="${r.ok ? 'good' : 'bad'} verdict">${old ? 'Стало: ' : ''}${esc(r.verdict)}</p>`);
    if (oldScene && oldScene.report) rows.push(`<p class="${oldScene.report.ok ? 'good' : 'bad'}">Было: ${esc(oldScene.report.verdict)}</p>`);
    rows.push(`<p>Выгрузки: ${r.exports.map(x => esc(x.error ? `${x.root} — ${x.error}` : `${x.root} (элементов IFC ${x.ifcElements})`)).join(', ')}</p>`);
    rows.push('<table><tr><th>Объект плана</th><th>Выгрузка</th><th>Часть: объект модели / свойства</th><th>SubId</th><th>Владелец id</th>' +
      `<th>Номер в id</th><th>Id в IFC</th><th>Проблема</th>${old ? '<th>Было: номер</th><th>Было: проблема</th>' : ''}</tr>`);
    eachPart(scene, (object, part, i, key) => {
      const was = old && old.get(key);
      const cls = part.problems.length ? 'problem' : was && was.problems.length ? 'fixed' : '';
      rows.push(`<tr class="${cls}">` +
        (i === 0 ? `<td rowspan="${object.parts.length}">${esc(object.title)}<br><small>${esc(object.type)}, handle ${esc(object.handle)}</small></td>` : '') +
        `<td>${esc(part.export)}</td><td>${esc(part.model)}${part.properties ? ' / ' + esc(part.properties) : ''}</td>` +
        `<td>${part.subId == null ? 'нет (счётчик)' : part.subId}</td><td>${esc(part.owner)} <small>${esc(part.ownerType)}</small></td>` +
        `<td>${numberOf(part)}</td><td class="id">${esc(part.id)}</td><td>${esc(state(part))}</td>` +
        (old ? (was ? `<td>${numberOf(was)}</td><td>${esc(state(was))}</td>` : '<td colspan="2">нет пары</td>') : '') + '</tr>');
    });
    rows.push('</table>');
  }
  return `<!DOCTYPE html><html lang="ru"><head><meta charset="utf-8"><title>${esc(title)}</title><style>
body{font-family:Segoe UI,Arial,sans-serif;font-size:13px;margin:16px}table{border-collapse:collapse;margin-bottom:24px}
td,th{border:1px solid #bbb;padding:3px 6px;vertical-align:top}th{background:#eee}.id{font-family:Consolas,monospace}
.problem td{background:#fde2e2}.fixed td{background:#e2f6e2}.good{color:#176317}.bad{color:#a11}.verdict{font-size:16px;font-weight:bold}
.project{color:#777;margin-top:-8px}small{color:#666}</style></head><body>
<h1>${esc(title)}</h1>
<p>Id части = AcId владельца + номер: SubId части, без SubId — счётчик частей владельца в выгрузке. «случайный id» — номер повторился,
IFC подставил Guid.NewGuid(); «пустой владелец» — номер общий на всю выгрузку; «нестабилен» — в другой выгрузке та же часть получила другой id.
${before ? 'Зелёным — части, у которых проблема была и ушла.' : ''}</p>
<p>Отчёт: ${esc(report.created)}${before ? `; было: ${esc(before.created)}` : ''}.</p>
${rows.join('\n')}</body></html>`;
}

function writeHtml(file, beforeFile) {
  const out = file.replace(/\.json$/i, '') + '.html';
  fs.writeFileSync(out, html(readJson(file), beforeFile ? readJson(beforeFile) : null, 'PSA-12986: id объектов модели в IFC'), 'utf8');
  return out;
}

async function main() {
  const options = parseArgs(process.argv.slice(2));
  const [command, target] = options._;
  if (command === 'run' && PRODUCTS[target]) {
    const file = await run(target, options);
    console.log(`Отчёт: ${writeHtml(file, options.before)}`);
  } else if (command === 'html' && target) {
    console.log(`Отчёт: ${writeHtml(path.resolve(target), options.before)}`);
  } else {
    console.error('node id-report.js run heating|electro [--before <старый.json>] [--out <каталог>] [--url <MCP>] [--config <json>]\n' +
      'node id-report.js html <отчёт.json> [--before <старый.json>]');
    process.exit(2);
  }
}

main().catch(e => { console.error(`ОШИБКА: ${e.message}`); process.exit(1); });
