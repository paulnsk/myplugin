using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Guard;
using MyPlugin.HierarchyTestCommands;
using MyPlugin.Mcp.Protocol;
using Nanosoft.Studio.Solution;
using Newtonsoft.Json.Linq;

namespace MyPlugin.Mcp.Tools;

/// <summary>
/// Тестовый стенд иерархии (HierarchyTestCommands) без итоговых окон: сцены команд CW_HIERARCHY_TEST_GENERATE_*,
/// выгрузка CW_HIERARCHY_TEST_GENERATE3D_ALL и проверка CW_HIERARCHY_TEST_VALIDATE возвращают результат в ответе.
/// </summary>
internal sealed class McpHierarchyTestTools
{
    private static readonly (string Name, string Command, string Description, Func<HierarchyTestScene> Create)[] Scenes =
    {
        ("sample", "CW_HIERARCHY_TEST_GENERATE_SAMPLE",
            "Семь тестов на Плане 1: парк с вложенностью и копиями, физическое здание с этажами, диагностика, вогнутые контуры, виртуальное здание, маркер вне контура, этаж внутри здания; повернутая копия подзоны на Плане 2. На неё рассчитана проверка.",
            HierarchyTestScene.Create),
        ("sample_error", "CW_HIERARCHY_TEST_GENERATE_SAMPLE_ERROR",
            "Две совпадающие зоны ERROR-1/ERROR-2: выгрузка 3D должна остановиться ошибкой билдера о равных площадях.",
            HierarchyTestScene.CreateError),
        ("rotations", "CW_HIERARCHY_TEST_GENERATE_ROTATIONS",
            "План 1: ромашка поворотов. План 2: закрученная башня. План 3: Академпарк с переходом.",
            HierarchyRotationScene.Create),
        ("basic", "CW_HIERARCHY_TEST_GENERATE_BASIC",
            "План 1: территория, зона и её отдельная копия. План 2: копия зоны с отметкой +5 м.",
            HierarchyBasicScene.Create),
        ("psa12722", "CW_HIERARCHY_TEST_GENERATE_PSA12722",
            "Один план, кейсы рядами (подписи контуров, нода с единственным контуром и др.), над каждым — что проверять.",
            HierarchyPsa12722Scene.Create),
        ("psa12707", "CW_HIERARCHY_TEST_GENERATE_PSA12707",
            "Один план, кейсы смены Id контура в «Модели объекта»: что поменять и что произойдёт, написано в Id.",
            HierarchyPsa12707Scene.Create),
        ("psa12986_canal", "CW_HIERARCHY_TEST_GENERATE_PSA12986_CANAL",
            "PSA-12986, коллизия id: в зоне труба и короб по трассе с одним изломом — у двух прямых отрезков канала один SubId. " +
            "Ждём: у каждого канала второй отрезок — «случайный id». Отчёт — ifc_id_collisions.",
            HierarchyPsa12986Scene.Create)
    };

    private static readonly (string Name, string DemoId, string Description)[] Demos =
    {
        ("psa12661_old", "PSA12661_OLD",
            "nanoCAD BIM ВК. Здание 1 по старой модели: три этажа с маркерами без территории и контура здания, сеть В1 по стоякам."),
        ("psa12661_boiler", "PSA12661_BOILER",
            "nanoCAD BIM ВК. Самое полное: территория с зонами (котельная, полив, душевые), здания 1–3, зона без маркера вне территории, пять сетей В1 с разрывами и стояками."),
        ("psa12661_no_floors", "PSA12661_NO_FLOORS",
            "nanoCAD BIM ВК. Территория без этажей: ввод и четыре прибора на территории, связь разрывами."),
        ("psa12816_error_loop", "PSA12816_ERROR_LOOP",
            "nanoCAD BIM ВК. Три сети с кольцом: старое здание, зона ввода → этаж здания 2 на территории, кольцо в зоне."),
        ("psa12986_bypass", "PSA12986_BYPASS",
            "nanoCAD BIM Отопление. PSA-12986, коллизия id: радиатор с байпасом и трёхходовым краном в зоне — отрезок байпаса (счётчик 0) и кран (SubId 0). " +
            "Ждём: у владельца «байпас» кран — «случайный id». Отчёт — ifc_id_collisions."),
        ("psa12986_radiator", "PSA12986_RADIATOR",
            "nanoCAD BIM Отопление. PSA-12986, нестабильный id: территория, в двух зонах по радиатору с краном Маевского, между ними труба Т1/Т2; " +
            "удлинители резьбы без владельца — их id зависит от состава выгрузки. Ждём: части «удлинитель резьбы» с пометками «пустой владелец» и «нестабилен» " +
            "(в выгрузке территории и зоны разные номера). Подводка крана Маевского — SubId 1 у радиатора, пока без коллизии. Отчёт — ifc_id_collisions (территория и обе зоны).")
    };

    /// <summary>Описание сцены или демо по имени из test_scenes; null — такой нет.</summary>
    internal static string? SceneDescription(string name) =>
        Scenes.FirstOrDefault(x => x.Name == name).Description ?? Demos.FirstOrDefault(x => x.Name == name).Description;

    private readonly McpCadContext _context;
    private readonly Lazy<HierarchyTestServices> _services = new(() => new HierarchyTestServices());

    internal McpHierarchyTestTools(McpCadContext context)
    {
        ThrowIf.Argument.IsNull(context, nameof(context));
        _context = context;
    }

    internal void Register(McpToolRegistry tools)
    {
        ThrowIf.Argument.IsNull(tools, nameof(tools));
        tools.Add("test_scenes", "Сцены тестового стенда иерархии для test_scene_generate: имя, команда стенда, содержимое, планы.",
            new JObject(), Array.Empty<string>(), _ => new
            {
                scenes = Scenes.Select(x => new
                {
                    name = x.Name, command = x.Command, description = x.Description,
                    plans = x.Create().Contours.Select(c => c.Plan).Prepend(HierarchyTestConstants.FirstPlanName).Distinct().ToArray()
                }).Concat(Demos.Select(x => new
                {
                    name = x.Name, command = "CW_HIERARCHY_TEST_GENERATE_" + x.DemoId, description = x.Description,
                    plans = new[] { HierarchyTestConstants.FirstPlanName }
                })).ToArray()
            }, usesCad: false);
        tools.Add("test_scene_generate", "Создать сцену стенда в НОВОМ или пустом каталоге и оставить проект открытым. Сцены стенда — в Электрике, " +
                                         "демо psa12661_*/psa12816_* — в nanoCAD BIM ВК, psa12986_bypass/radiator — в nanoCAD BIM Отопление. Рабочий набор должен быть закрыт (project_close). " +
                                         "Для сцен стенда рядом с .csw пишется паспорт hierarchy-test-scene.json с фактическими Guid контуров и исходными точками объектов; " +
                                         "для демо ВК паспорта нет, в ответе журнал генератора (log) и признак created.",
            new JObject
            {
                ["scene"] = McpSchema.String("Имя из test_scenes."),
                ["directory"] = McpSchema.String("Полный путь нового или пустого каталога; его имя станет именем проекта.")
            }, new[] { "scene", "directory" }, Generate, changesModel: true);
        tools.Add("test_scene_export3d_all", "CW_HIERARCHY_TEST_GENERATE3D_ALL без итогового окна: каждый верхний рут в 3D DWG, первый ещё раз со вставкой " +
                                             "X=12345, Y=-6789, Z=2345 мм, поворот -17°. Окно выбора рута заполняется настоящими кликами мыши: nanoCAD должен " +
                                             "быть на переднем плане и не перекрыт, мышь не трогать. Ошибка билдера или автовыбора прерывает обход.",
            new JObject(), Array.Empty<string>(), _ => ExportAll(), changesModel: true);
        tools.Add("test_scene_validate", "CW_HIERARCHY_TEST_VALIDATE без окна: сверяет все сохранённые выгрузки проекта с паспортом (светильники и трассы, допуск 0.01 мм). " +
                                         "Правила ожиданий писались под сцену sample.",
            new JObject(), Array.Empty<string>(), _ => Validate());
    }

    private object Generate(JObject args)
    {
        var name = args.Value<string>("scene");
        var scene = Scenes.FirstOrDefault(x => x.Name == name);
        var demo = Demos.FirstOrDefault(x => x.Name == name);
        if (scene.Create == null && demo.DemoId == null)
        {
            throw new ArgumentException("Неизвестная сцена. Вызови test_scenes.");
        }
        var workspace = global::Nanosoft.Studio.Studio.Instance.Workspace;
        if (workspace.IsOpened)
        {
            throw new InvalidOperationException("Сначала закрой рабочий набор (project_close): стенд закрыл бы его с окном сохранения.");
        }
        var directory = Path.GetFullPath(args.Value<string>("directory")!).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrWhiteSpace(Path.GetFileName(directory)))
        {
            throw new ArgumentException("Нужен подкаталог, а не корень диска.");
        }
        if (Directory.Exists(directory))
        {
            if (Directory.EnumerateFileSystemEntries(directory).Any())
            {
                throw new ArgumentException("Каталог должен быть новым или пустым: " + directory);
            }
            // Стенд создаёт каталог проекта сам и отказывается работать в существующем.
            Directory.Delete(directory);
        }

        string? scenePath = null;
        var log = new List<string>();
        if (demo.DemoId != null)
        {
            ProductModules.GenerateDemo(demo.DemoId, directory, log.Add);
        }
        else
        {
            scenePath = _services.Value.GenerateScene(scene.Create!(), directory);
        }
        var project = _context.Project(null);
        return new
        {
            scene = name,
            created = demo.DemoId == null || log.Any(x => x.StartsWith(demo.DemoId + ": проект создан.", StringComparison.Ordinal)),
            log,
            workspacePath = workspace.Path,
            projectPath = project.Path,
            plans = project.Documents.OfType<IDocument>()
                .Where(x => string.Equals(Path.GetExtension(x.Path), ".dwg", StringComparison.OrdinalIgnoreCase))
                .Select(x => new { name = x.Text, path = x.Path }).ToArray(),
            scenePath,
            next = "ifc_hierarchy_roots / ifc_export_hierarchy / ifc_id_collisions; test_scene_export3d_all, затем test_scene_validate"
        };
    }

    private object ExportAll()
    {
        _context.RequireProject();
        var exports = _services.Value.ExportAllRecords();
        return new
        {
            exports = exports.Select(x => new
            {
                root = x.Result.RootText, rootKind = x.Result.RootKind, rootId = x.Result.RootId,
                coordinates = x.Coordinates, status = HierarchyTestExportService.Status(x.Result),
                insertion = new { x = x.Result.X, y = x.Result.Y, z = x.Result.Z, rotation = x.Result.Rotation },
                selectedContours = x.Result.SelectedContours.Length,
                dwgPath = x.Result.DwgPath,
                emptyModelMessage = x.Result.EmptyModelMessage,
                errors = x.Result.GenerationErrors,
                warnings = x.Result.GenerationWarnings
            }).ToArray(),
            next = "test_scene_validate"
        };
    }

    private object Validate()
    {
        _context.RequireProject();
        var (summary, diagnostics) = _services.Value.ValidateRecords()
            ?? throw new InvalidOperationException("Нет сохранённых тестовых выгрузок. Вызови test_scene_export3d_all.");
        return new
        {
            ok = diagnostics.Count == 0,
            summary,
            errors = diagnostics.Select(x => x.Message).ToArray()
        };
    }
}
