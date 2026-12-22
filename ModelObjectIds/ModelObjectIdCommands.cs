using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MyPlugin.Mcp.Tools;
using Newtonsoft.Json;

namespace MyPlugin.ModelObjectIds;

/// <summary>
/// Команды PSA-12986: сцена → выгрузка IFC в память → окно отчёта и JSON в соседней с проектом папке «&lt;папка проекта&gt;-report»,
/// чтобы папку проекта можно было отдать как есть
/// (по нему Mcp\Tests\Ifc\id-report.js строит HTML и сравнение было/стало).
/// </summary>
internal static class ModelObjectIdCommands
{
    /// <summary>Сцена из модуля продукта; отчёт — только если генератор написал, что проект создан (иначе причина в консоли).</summary>
    internal static void GenerateDemo(string scene, string demoId)
    {
        var log = new List<string>();
        ProductModules.GenerateDemo(demoId, null, log.Add);
        if (log.Any(x => x.StartsWith(demoId + ": проект создан.", StringComparison.Ordinal)))
        {
            Show(scene);
        }
    }

    /// <summary>Отчёт по открытому проекту: каждый верхний узел иерархии и его прямые потомки.</summary>
    internal static void Show(string scene)
    {
        var workspace = global::Nanosoft.Studio.Studio.Instance.Workspace;
        if (!workspace.IsOpened)
        {
            throw new InvalidOperationException("Откройте проект с контурами иерархии.");
        }
        var report = ModelObjectIdReport.Build(null);
        var directory = Directory.CreateDirectory(Path.GetDirectoryName(workspace.Path)! + "-report").FullName;
        var path = Path.Combine(directory, $"model-object-ids-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        File.WriteAllText(path, JsonConvert.SerializeObject(new { created = DateTime.Now, scenes = new[] { Record(scene, workspace.Path, report) } }, Formatting.Indented));
        ModelObjectIdWindow.Show(report, scene, McpHierarchyTestTools.SceneDescription(scene), path);
    }

    /// <summary>Запись сцены в файле отчёта; тот же вид id-report.js собирает из ответов MCP.</summary>
    private static object Record(string scene, string project, ModelObjectIdReport report) =>
        new { scene, expected = McpHierarchyTestTools.SceneDescription(scene), project, report = report.Describe(true, int.MaxValue) };
}
