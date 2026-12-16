// Вызов инструментов MCP-сервера плагина по HTTP JSON-RPC без таймаута: выгрузка большого проекта идёт минутами.
// «CAD is busy» и открытое окно BIM проверяются сервером до выполнения инструмента, поэтому такой вызов безопасно повторить.
'use strict';
const http = require('http');

const BUSY = /CAD is busy|A BIM dialog is open/;
let nextId = 0;

function post(url, body) {
  const data = Buffer.from(JSON.stringify(body), 'utf8');
  return new Promise((resolve, reject) => {
    const request = http.request(url, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json; charset=utf-8', 'Content-Length': data.length, 'MCP-Protocol-Version': '2025-11-25' }
    }, response => {
      const chunks = [];
      response.on('data', x => chunks.push(x));
      response.on('end', () => {
        const text = Buffer.concat(chunks).toString('utf8');
        if (response.statusCode !== 200) return reject(new Error(`HTTP ${response.statusCode}: ${text}`));
        try { resolve(JSON.parse(text)); } catch (e) { reject(e); }
      });
    });
    request.on('error', reject);
    request.end(data);
  });
}

const sleep = ms => new Promise(r => setTimeout(r, ms));

// Возвращает value ответа; ошибку инструмента бросает с полем details. Пока CAD занят — ждёт до busyLimitMs.
async function callTool(url, name, args = {}, { onBusy = () => {}, busyLimitMs = 10 * 60 * 1000 } = {}) {
  for (let waited = 0; ; waited += 3000) {
    const response = await post(url, { jsonrpc: '2.0', id: ++nextId, method: 'tools/call', params: { name, arguments: args } });
    if (response.error) throw new Error(`${name}: ${response.error.message}`);
    const data = JSON.parse(response.result.content[0].text);
    if (!response.result.isError) return data.value;
    if (BUSY.test(data.message) && waited < busyLimitMs) {
      onBusy(data.message);
      await sleep(3000);
      continue;
    }
    const error = new Error(data.message);
    error.details = data;
    error.busy = BUSY.test(data.message);
    throw error;
  }
}

module.exports = { callTool };
