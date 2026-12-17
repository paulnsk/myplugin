// Прогон выгрузок IFC/3D через MCP-сервер плагина и проверка результатов одним запуском на продукт.
//   node ifc-run.js vk|electro [--etalon <zip>|none] [--scenes a,b|none] [--out <каталог прогонов>] [--url <MCP>] [--tol мм] [--config <json>]
//   node ifc-run.js analyze <папка прогона> [--tol мм]  — только проверки по готовым manifest.json
// Значения по умолчанию — ifc-run.config.json рядом со скриптом (локальный, не в git; образец — ifc-run.config.example.json).
// Эталон (zip проекта) распаковывается в новую папку прогона; открывается только эта копия.
'use strict';
const fs = require('fs');
const os = require('os');
const path = require('path');
const { execFileSync } = require('child_process');
const { callTool } = require('./mcp-client');
const { analyzeRun, safeKey } = require('./ifc-checks');

const PRODUCTS = {
  vk: { application: 'WaterSupply', scenes: ['psa12661_old', 'psa12661_boiler', 'psa12661_no_floors', 'psa12816_error_loop'] },
  electro: { application: 'Electrica', scenes: ['sample', 'rotations', 'basic', 'psa12722', 'psa12707'] }
};

function parseArgs(argv) {
  const options = { _: [] };
  for (let i = 0; i < argv.length; i++) {
    if (argv[i].startsWith('--')) options[argv[i].slice(2)] = argv[++i];
    else options._.push(argv[i]);
  }
  return options;
}

function loadConfig(file) {
  if (!fs.existsSync(file)) return {};
  return JSON.parse(fs.readFileSync(file, 'utf8').replace(/^﻿/, ''));
}

// Местное время: YYYYMMDD-HHmmss.
const stamp = () => { const d = new Date(); return new Date(d - d.getTimezoneOffset() * 60000).toISOString().slice(0, 19).replace(/[-:]/g, '').replace('T', '-'); };

function unzip(zip, destination) {
  fs.mkdirSync(destination, { recursive: true });
  execFileSync('powershell', ['-NoProfile', '-NonInteractive', '-Command',
    'Add-Type -AssemblyName System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::ExtractToDirectory($env:IFC_RUN_ZIP, $env:IFC_RUN_DEST, [Text.Encoding]::UTF8)'],
  { env: { ...process.env, IFC_RUN_ZIP: zip, IFC_RUN_DEST: destination }, stdio: 'inherit' });
}

function findWorkspaces(dir) {
  return fs.readdirSync(dir, { withFileTypes: true }).flatMap(e => {
    const full = path.join(dir, e.name);
    return e.isDirectory() ? (e.name.toLowerCase() === 'backup' ? [] : findWorkspaces(full)) : path.extname(e.name).toLowerCase() === '.csw' ? [full] : [];
  });
}

class Runner {
  constructor(url, runDir) {
    this.url = url;
    this.runDir = runDir;
  }

  log(line) {
    console.log(line);
    fs.appendFileSync(path.join(this.runDir, 'run.log'), `${stamp().slice(9)} ${line}\n`, 'utf8');
  }

  async mcp(name, args = {}) {
    this.log(`→ ${name} ${JSON.stringify(args)}`);
    let waiting = false;
    const started = Date.now();
    const value = await callTool(this.url, name, args, {
      onBusy: message => { if (!waiting) this.log(`  ждём: ${message} (если в nanoCAD открыто окно — закройте его)`); waiting = true; }
    });
    this.log(`  ${((Date.now() - started) / 1000).toFixed(1)} с`);
    return value;
  }

  // Шаг, ошибка которого записывается в manifest и не останавливает прогон; занятый CAD останавливает.
  async step(manifest, record, action) {
    try {
      record.response = await action();
    } catch (e) {
      if (e.busy) throw e;
      record.error = e.message;
      this.log(`  ОШИБКА: ${e.message}`);
    }
    manifest.exports.push(record);
    this.save(manifest);
  }

  save(manifest) {
    fs.writeFileSync(path.join(manifest.directory, 'manifest.json'), JSON.stringify(manifest, null, 1), 'utf8');
  }

  async pipeline(manifest) {
    const dir = manifest.directory;
    const roots = await this.mcp('ifc_hierarchy_roots');
    manifest.roots = roots.roots;
    manifest.rootDiagnostics = roots.diagnostics;
    this.save(manifest);
    const exportNew = (key, n) => this.step(manifest, { type: 'new', key, n, file: path.join(dir, `new${n}_${safeKey(key)}.ifc`) },
      () => this.mcp('ifc_export_hierarchy', { path: path.join(dir, `new${n}_${safeKey(key)}.ifc`), root: key }));
    for (const top of roots.roots) {
      // Первым строим модель здесь: первое построение может поменять чертёж (каналы вертикальных участков в Электрике).
      try {
        manifest.collisions[top.key] = await this.mcp('ifc_id_collisions', { roots: [top.key], limit: 10 });
      } catch (e) {
        if (e.busy) throw e;
        manifest.collisions[top.key] = { error: e.message };
      }
      await exportNew(top.key, 1);
      await exportNew(top.key, 2);
      const nodes = [];
      const walk = (node, isTop) => {
        if (!isTop && /^(Building|Zone):/.test(node.key)) nodes.push(node);
        const floor = node.key.startsWith('Building:') && node.children.find(c => c.key.startsWith('Floor:'));
        if (floor) nodes.push(floor);
        for (const c of node.children) if (!c.key.startsWith('Floor:')) walk(c, false);
      };
      walk(top, true);
      for (const node of nodes) await exportNew(node.key, 1);
      const buildings = [];
      const collect = node => { if (node.key.startsWith('Building:') && node.children.some(c => c.key.startsWith('Floor:'))) buildings.push(node.key); node.children.forEach(collect); };
      collect(top);
      for (const key of buildings) {
        const number = key.slice('Building:'.length);
        for (const n of [1, 2]) {
          const file = path.join(dir, `old${n}_b${safeKey(number)}.ifc`);
          await this.step(manifest, { type: 'old', key, n, building: number, file }, () => this.mcp('ifc_export_buildings', { path: file, building: number }));
        }
      }
      for (const key of [top.key, ...nodes.map(x => x.key)]) {
        const file = path.join(dir, `3d_${safeKey(key)}.dwg`);
        await this.step(manifest, { type: '3d', key, file }, async () => {
          const r = await this.mcp('hierarchy_3d_export', { path: file, root: key });
          delete r.dump;
          return r;
        });
      }
    }
  }

  async closeProject() {
    const context = await this.mcp('app_context');
    if (context.workspacePath) await this.mcp('project_close');
    return this.mcp('drawings_close', { pattern: path.join(this.runDir, '*') });
  }

  async project(manifest, open) {
    fs.mkdirSync(manifest.directory, { recursive: true });
    this.log(`\n=== ${manifest.name}`);
    try {
      if (await open()) await this.pipeline(manifest);
    } catch (e) {
      manifest.errors.push(e.message);
      this.log(`  ОШИБКА: ${e.message}`);
      if (e.busy) throw e;
    } finally {
      this.save(manifest);
    }
    manifest.closed = await this.closeProject();
    this.save(manifest);
  }
}

async function run(productName, options, config) {
  const product = PRODUCTS[productName];
  const settings = { ...(config[productName] || {}) };
  const url = options.url || config.url || 'http://127.0.0.1:19426/mcp/';
  const etalon = options.etalon || settings.etalon;
  const scenesOption = options.scenes || (settings.scenes && settings.scenes.join(','));
  const scenes = scenesOption === 'none' ? [] : scenesOption ? scenesOption.split(',') : product.scenes;
  const runsDir = options.out || config.runsDirectory || path.join(os.tmpdir(), 'ifc-mcp-runs');
  const tol = Number(options.tol || config.tolerance || 0.5);
  if (!etalon) throw new Error('Не задан эталон: --etalon <zip> или ifc-run.config.json (--etalon none — без него).');
  if (etalon !== 'none' && !fs.existsSync(etalon)) throw new Error(`Нет эталона ${etalon}`);

  const runDir = path.join(runsDir, `${productName}-${stamp()}`);
  fs.mkdirSync(runDir, { recursive: true });
  const runner = new Runner(url, runDir);
  runner.log(`прогон ${productName}: ${runDir}`);
  try {
    await runner.mcp('server_status');
  } catch (e) {
    throw new Error(`MCP не отвечает на ${url}: запустите nanoCAD (${product.application}) и выполните CW_MCP_START. ${e.message}`);
  }
  const context = await runner.mcp('app_context');
  if (!context.product) throw new Error('В ответе app_context нет product: старая сборка плагина, соберите !собрать.bat.');
  if (context.product !== product.application) throw new Error(`Запущен продукт ${context.product}, для ${productName} нужен ${product.application}.`);
  if (context.workspacePath) throw new Error(`Открыт рабочий набор ${context.workspacePath}. Закройте его вручную: project_close записывает файлы проекта.`);
  const available = new Set((await runner.mcp('test_scenes')).scenes.map(s => s.name));
  const unknown = scenes.filter(s => !available.has(s));
  if (unknown.length) throw new Error(`Плагин не знает сцен ${unknown.join(', ')}: старая сборка плагина?`);

  try {
    if (etalon !== 'none') {
      const directory = path.join(runDir, 'etalon');
      const manifest = { name: path.basename(etalon, '.zip'), kind: 'etalon', source: etalon, directory, exports: [], collisions: {}, errors: [] };
      await runner.project(manifest, async () => {
        const proj = path.join(directory, 'proj');
        runner.log(`распаковка ${etalon} → ${proj}`);
        unzip(etalon, proj);
        const workspaces = findWorkspaces(proj);
        if (workspaces.length !== 1) throw new Error(`В эталоне должен быть один .csw, найдено ${workspaces.length}.`);
        manifest.name = path.basename(workspaces[0], '.csw');
        manifest.workspace = workspaces[0];
        await runner.mcp('project_open', { path: workspaces[0] });
        return true;
      });
    }
    for (const scene of scenes) {
      const directory = path.join(runDir, 'scenes', scene);
      const manifest = { name: scene, kind: 'scene', scene, directory, exports: [], collisions: {}, errors: [] };
      await runner.project(manifest, async () => {
        const generated = await runner.mcp('test_scene_generate', { scene, directory: path.join(directory, 'proj') });
        manifest.workspace = generated.workspacePath;
        manifest.generate = { created: generated.created, log: generated.log };
        if (!generated.created) throw new Error('Сцена не создана (created = false), см. generate.log в manifest.json.');
        return true;
      });
    }
  } finally {
    const result = analyzeRun(runDir, tol, { product: productName, application: product.application, url });
    runner.log(`\nИтог: ${result.status} — PASS ${result.counts.PASS}, KNOWN ${result.counts.KNOWN}, FAIL ${result.counts.FAIL}. Отчёт: ${path.join(runDir, 'report.md')}`);
  }
}

async function main() {
  const options = parseArgs(process.argv.slice(2));
  const config = loadConfig(options.config || path.join(__dirname, 'ifc-run.config.json'));
  const [command, target] = options._;
  if (command === 'analyze' && target) {
    const result = analyzeRun(path.resolve(target), Number(options.tol || config.tolerance || 0.5), { product: options.product });
    console.log(`Итог: ${result.status} — PASS ${result.counts.PASS}, KNOWN ${result.counts.KNOWN}, FAIL ${result.counts.FAIL}. Отчёт: ${path.join(path.resolve(target), 'report.md')}`);
    return;
  }
  if (!PRODUCTS[command]) {
    console.error('node ifc-run.js vk|electro [--etalon <zip>|none] [--scenes a,b|none] [--out <каталог>] [--url <MCP>] [--tol мм] [--config <json>]\n' +
      'node ifc-run.js analyze <папка прогона> [--tol мм]');
    process.exit(2);
  }
  await run(command, options, config);
}

main().catch(e => { console.error(`ОШИБКА: ${e.message}`); process.exit(1); });
