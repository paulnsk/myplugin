# Тесты выгрузки IFC и 3D через MCP

Методика (что запустить, известные отличия, где эталоны) — в базе знаний: `D:\ProjectStudioKB\Тестирование\IFC через MCP\IFC_ТЕСТИРОВАНИЕ_МЕТОДИКА.md`.

Нужны node 18+, nanoCAD нужного продукта с плагином и запущенным `CW_MCP_START`, без открытого проекта.

- `ifc-run.js` — прогон одним запуском на продукт: `node ifc-run.js vk|electro`; только проверки по готовой папке прогона: `node ifc-run.js analyze <папка>`. Пути эталона и папки прогонов — параметрами или в `ifc-run.config.json` (локальный, не в git; образец — `ifc-run.config.example.json`).
- `id-report.js` — PSA-12986: сцены коллизий id через MCP и HTML-отчёт с частями объектов и их id (`node id-report.js run heating|electro`), сравнение было/стало (`--before <старый json>`), HTML по JSON команды CAD (`node id-report.js html <json>`).
- `ifc-checks.js` — проверки и отчёт `report.md`/`report.json`; `mcp-client.js` — вызов MCP по HTTP.
- Ручной разбор: `ifc-report.js` (id, дубли, контейнеры, сравнение двух IFC), `ifc-geometry.js` (геометрия двух IFC), `ifc-vs-3d.js` (IFC против дампа 3D, подбор поворота/отражения), `ifc-storey-offsets.js`, `stand-sign-vs-3d.js`; общий разбор STEP — `ifc-model.js`.
