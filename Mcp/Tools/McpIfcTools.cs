using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Evos.Api.Model.Output;
using Guard;
using MyPlugin.Mcp.Protocol;
using Nanosoft.Acad.BuildingModel;
using Nanosoft.Acad.Net;
using Nanosoft.CAE.GUI;
using Nanosoft.CAE.Module.BuildingModel;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy.Diagnostics;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy.Models;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy.Processors.Builder;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy.Selection;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy.Selection.Coordinates;
using Nanosoft.CAE.Project.Ifc.Interfaces;
using Nanosoft.IfcTools;
using Nanosoft.Piping.Common.Module;
using Nanosoft.Platform.FormExtension;
using Nanosoft.Platform.PlatformIfaces;
using Nanosoft.Collections.WriteProtected.Constant.List;
using Nanosoft.Utils;
using Newtonsoft.Json.Linq;

namespace MyPlugin.Mcp.Tools;

/// <summary>
/// Выгрузка IFC штатными командами продукта без окон: путь передаётся параметром, окно выбора контуров
/// заменяется выбором узла целиком, окна диагностики и сообщений перехватываются и возвращаются в ответе.
/// </summary>
internal sealed class McpIfcTools
{
    private readonly McpCadContext _context;

    internal McpIfcTools(McpCadContext context)
    {
        ThrowIf.Argument.IsNull(context, nameof(context));
        _context = context;
    }

    internal void Register(McpToolRegistry tools)
    {
        ThrowIf.Argument.IsNull(tools, nameof(tools));
        tools.Add("ifc_hierarchy_roots", "Дерево иерархии контуров (территории, зоны, здания, этажи) с ключами узлов для ifc_export_hierarchy. Загружает сеть проекта.",
            new JObject(), Array.Empty<string>(), _ => Roots());
        tools.Add("ifc_export_hierarchy", "Новая выгрузка IFC по иерархии (команда «IFC»), выбран узел целиком со всем поддеревом. Перезаписывает файл.",
            new JObject
            {
                ["path"] = McpSchema.String("Полный путь .ifc."),
                ["root"] = McpSchema.String("Ключ узла из ifc_hierarchy_roots, например Building:1 или Territory:Т1. Можно опустить, если корень один.")
            }, new[] { "path" }, ExportHierarchy);
        tools.Add("ifc_export_buildings", "Старая выгрузка IFC по зданиям (команда «IFC (по зданиям)»): одно здание, все его этажи, пустая матрица вставки. " +
                                          "Окно выбора здания заполняется программно. Перезаписывает файл.",
            new JObject
            {
                ["path"] = McpSchema.String("Полный путь .ifc."),
                ["building"] = McpSchema.String("Номер здания или его название из окна выбора (например «Здание 2»). По умолчанию единственное или первое здание с этажами.")
            }, new[] { "path" }, ExportBuildings);
        tools.Add("ifc_id_collisions", "Объекты модели узла иерархии и их id по схеме IfcObjectFactory (SubId, иначе счётчик на владельца с 0): " +
                                       "сводка по классам и группы владельцев, где id совпадают (там IFC ставит случайный id).",
            new JObject
            {
                ["root"] = McpSchema.String("Ключ узла из ifc_hierarchy_roots; можно опустить, если корень один."),
                ["limit"] = McpSchema.Integer("Сколько групп с коллизиями вернуть, по умолчанию 30.")
            }, Array.Empty<string>(), Collisions);
    }

    private object Collisions(JObject args)
    {
        var (model, diagnostics) = BuildHierarchy();
        var root = FindRoot(model, args.Value<string>("root"), out var error) ?? throw new ArgumentException(error);
        var result = CwPlatform.ResolveNotNull<IAreaObjectsProvider>().GetAllObjectsFromArea(model, root, BuildingModelContext.Default);
        diagnostics.AddRange(result.Diagnostics);
        var objects = result.Value ?? Array.Empty<ModelObjectWithPlanObject>();
        var items = objects.Select(x => new
        {
            Owner = x.ModelObject.Owner.ToGuid(),
            Plan = x.PlanObject,
            Model = x.ModelObject.GetType().Name,
            Properties = x.ModelObject.PropertiesObject?.GetType().Name ?? "null",
            SubId = (x.ModelObject.PropertiesObject as IBuildingModelObjectSubId)?.SubId
        }).ToArray();
        var groups = items.GroupBy(x => x.Owner).Select(g =>
        {
            var counted = g.Count(x => x.SubId == null);
            var ids = g.Where(x => x.SubId != null).Select(x => x.SubId!.Value).Concat(Enumerable.Range(0, counted)).ToArray();
            return new { Owner = g.Key, Items = g.ToArray(), Collided = ids.Length - ids.Distinct().Count() };
        }).Where(x => x.Collided > 0).OrderByDescending(x => x.Collided).ToArray();
        return new
        {
            root = Key(root),
            succeeded = result.Succeeded,
            objects = items.Length,
            owners = items.Select(x => x.Owner).Distinct().Count(),
            byClass = items.GroupBy(x => $"{x.Model} / {x.Properties} / {(x.SubId == null ? "счётчик" : "SubId")}")
                .Select(g => new { kind = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToArray(),
            collidedIds = groups.Sum(x => x.Collided),
            collisionGroups = groups.Length,
            collisionsByOwnerType = groups.GroupBy(x => x.Items[0].Plan.GetType().Name)
                .Select(g => new { ownerType = g.Key, groups = g.Count(), collided = g.Sum(x => x.Collided) }).ToArray(),
            samples = groups.Take(Math.Clamp(args.Value<int?>("limit") ?? 30, 1, 500)).Select(x => new
            {
                owner = x.Owner.ToString(),
                ownerType = x.Items[0].Plan.GetType().FullName,
                ownerTitle = x.Items[0].Plan.TitleName,
                collided = x.Collided,
                items = x.Items.GroupBy(i => $"{i.Model} / {i.Properties} / SubId={i.SubId?.ToString() ?? "счётчик"}")
                    .Select(i => new { kind = i.Key, count = i.Count() }).ToArray()
            }).ToArray(),
            diagnostics = diagnostics.Select(x => new { level = x.Level.ToString(), message = x.Message }).ToArray()
        };
    }

    private (AreaHierarchyModel Model, List<OperationOutputEntry> Diagnostics) BuildHierarchy()
    {
        _context.RequireProject();
        var net = CwPlatform.ResolveNotNull<IAcadNetFactory>().NewNet();
        net.Load();
        var diagnostics = new List<OperationOutputEntry>();
        return (CwPlatform.ResolveNotNull<IAreaHierarchyBuilder>().Build(net, diagnostics), diagnostics);
    }

    private static AreaHierarchyNode? FindRoot(AreaHierarchyModel model, string? key, out string? error)
    {
        var nodes = Nodes(model.Items).SelectMany(x => x.SelfAndDescendants()).ToArray();
        var root = key == null
            ? model.Items.Count == 1 ? model.Items[0] : null
            : nodes.SingleOrDefault(x => Key(x) == key);
        error = root == null ? $"Узел {key ?? "(не задан, корней несколько)"} не найден. Есть: {string.Join(", ", nodes.Select(Key))}" : null;
        return root;
    }

    private object Roots()
    {
        var (model, diagnostics) = BuildHierarchy();
        return new
        {
            roots = Nodes(model.Items).Select(Describe).ToArray(),
            diagnostics = diagnostics.Select(x => new { level = x.Level.ToString(), message = x.Message }).ToArray()
        };

        object Describe(AreaHierarchyNode node) => new
        {
            key = Key(node),
            contours = node.PhysicalContours.Count,
            children = Nodes(node.Children).Select(Describe).ToArray()
        };
    }

    private object ExportHierarchy(JObject args)
    {
        _context.RequireProject();
        var path = PreparePath(args);
        var rootKey = args.Value<string>("root");
        var command = CwPlatform.ResolveNotNull<IGenerateIfcByHierarchyToStreamCommand>();
        var selection = new WholeNodeSelection(rootKey);
        var reporter = Recorder.Create<IAreaHierarchyDiagnosticsReporter>();
        var messageBox = Recorder.Create<IMessageBox>();
        var dialogMessageBox = Recorder.Create<IDialogStackMessageBox>();
        var replacements = new Dictionary<string, object>
        {
            ["_selectionService"] = selection,
            ["_diagnosticsReporter"] = reporter,
            ["_messageBox"] = messageBox
        };
        // Поле есть только в свежих сборках продукта; в старых сообщение «нет объектов» идёт через _messageBox.
        if (TryFindField(command.GetType(), "_dialogStackMessageBox") != null)
        {
            replacements["_dialogStackMessageBox"] = dialogMessageBox;
        }
        var bytes = WithFields(command, replacements, () => command.GenerateIfcToStream(new Options(path)));
        if (selection.Error != null)
        {
            throw new ArgumentException(selection.Error);
        }
        return Result(path, bytes, selection.Selected, null, reporter, messageBox, dialogMessageBox);
    }

    private object ExportBuildings(JObject args)
    {
        _context.RequireProject();
        var path = PreparePath(args);
        var command = CwPlatform.ResolveNotNull<IGenerateIfcToStreamCommand>();
        var messageBox = Recorder.Create<IMessageBox>();
        // Окно выбора здания создаёт BuildingModelService внутри VirtualBuildingModelBuilder; подменить можно только его стек диалогов.
        var buildingService = CwPlatform.ResolveNotNull<IBuildingModelService>();
        var dialogStack = (IDialogStack)FindField(buildingService.GetType(), "_dialogStack").GetValue(buildingService)!;
        var selection = BuildingSelection.Create(dialogStack, args.Value<string>("building"));
        var bytes = WithFields(buildingService, new Dictionary<string, object> { ["_dialogStack"] = selection },
            () => WithFields(command, new Dictionary<string, object> { ["_messageBox"] = messageBox },
                () => command.GenerateIfcToStream(new Options(path))));
        if (selection.Error != null)
        {
            throw new ArgumentException(selection.Error);
        }
        return Result(path, bytes, null, selection.Selected ?? "окно выбора здания не перехвачено: его закрыл пользователь или оно не открывалось", null, messageBox);
    }

    private static string PreparePath(JObject args)
    {
        var path = Path.GetFullPath(args.Value<string>("path")!);
        if (!string.Equals(Path.GetExtension(path), ".ifc", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Нужен путь с расширением .ifc.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Delete(path);
        return path;
    }

    private static object Result(string path, byte[]? bytes, string? root, object? building, Recorder? reporter, params Recorder[] messageBoxes)
    {
        if (bytes != null)
        {
            File.WriteAllBytes(path, bytes);
        }
        return new
        {
            written = bytes != null,
            path = bytes != null ? path : null,
            size = bytes?.Length,
            root,
            building,
            note = bytes == null ? "Команда вернула null: ошибки иерархии/модели (см. diagnostics, messages) или ошибки сети, тогда продукт ставит в очередь команду исправления сети." : null,
            diagnostics = reporter?.Diagnostics.Select(x => new { level = x.Level.ToString(), message = x.Message }).ToArray(),
            messages = messageBoxes.SelectMany(x => x.Texts).ToArray()
        };
    }

    // Команды создаются на каждый Resolve, но поля всё равно восстанавливаем: не полагаемся на время жизни компонента.
    internal static T WithFields<T>(object target, IReadOnlyDictionary<string, object> replacements, Func<T> action)
    {
        var fields = replacements.Keys.ToDictionary(x => x, x => FindField(target.GetType(), x));
        var originals = fields.ToDictionary(x => x.Key, x => x.Value.GetValue(target));
        try
        {
            foreach (var (name, field) in fields)
            {
                field.SetValue(target, replacements[name]);
            }
            return action();
        }
        finally
        {
            foreach (var (name, field) in fields)
            {
                field.SetValue(target, originals[name]);
            }
        }
    }

    internal static FieldInfo FindField(Type type, string name) =>
        TryFindField(type, name) ?? throw new InvalidOperationException($"Перехват устарел: в {type.FullName} нет поля {name}.");

    private static FieldInfo? TryFindField(Type type, string name)
    {
        for (var current = type; current != null; current = current.BaseType)
        {
            var field = current.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field != null)
            {
                return field;
            }
        }
        return null;
    }

    // ConstantList тянет LINQ из StructLinq, на которую у плагина нет ссылки.
    private static IEnumerable<AreaHierarchyNode> Nodes(ConstantList<AreaHierarchyNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
        }
    }

    internal static string Key(AreaHierarchyNode node) => node switch
    {
        TerritoryNode x => "Territory:" + x.Id,
        ZoneNode x => "Zone:" + x.Id,
        BuildingNode x => "Building:" + x.Id,
        FloorNode x => $"Floor:{x.Id.BuildingId}/{x.Id.Number}",
        _ => throw new InvalidOperationException("Неизвестный тип узла: " + node.GetType().FullName)
    };

    private sealed class Options : IIfcGeneratorUserOptionsQuery
    {
        internal Options(string path)
        {
            FilePath = path;
        }

        public string FilePath { get; }

        public bool QueryOptions(IfcProjectInfo projectInfo) => true;
    }

    internal sealed class WholeNodeSelection: IHierarchySelectionService
    {
        private static readonly MethodInfo CreateForWholeNode = typeof(HierarchySelection).GetMethod(nameof(CreateForWholeNode), BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Перехват устарел: нет HierarchySelection.CreateForWholeNode.");
        private readonly string? _rootKey;
        internal string? Selected;
        internal string? Error;

        internal WholeNodeSelection(string? rootKey)
        {
            _rootKey = rootKey;
        }

        public HierarchySelection? Show(AreaHierarchyModel model)
        {
            ThrowIf.Argument.IsNull(model, nameof(model));
            var root = FindRoot(model, _rootKey, out Error);
            if (root == null)
            {
                return null;
            }
            Selected = Key(root);
            return (HierarchySelection)CreateForWholeNode.Invoke(null, new object[] { root, AreaHierarchyInsertAreaMatrix.EmptyMatrix })!;
        }
    }

    /// <summary>Стек диалогов BuildingModelService: вызовы уходят настоящему стеку, а окно выбора здания при показе
    /// заполняется через свою view model и закрывается как по OK. Мышь и клавиатура не участвуют.</summary>
    internal class BuildingSelection : DispatchProxy
    {
        private IDialogStack _inner = null!;
        private string? _building;
        internal object? Selected;
        internal string? Error;

        internal static BuildingSelection Create(IDialogStack inner, string? building)
        {
            ThrowIf.Argument.IsNull(inner, nameof(inner));
            var proxy = (BuildingSelection)(object)Create<IDialogStack, BuildingSelection>();
            proxy._inner = inner;
            proxy._building = building;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ThrowIf.Argument.IsNull(targetMethod, nameof(targetMethod));
            // Push получает окно с уже созданным HWND до ShowDialog.
            if (targetMethod.Name == nameof(IDialogStack.Push))
            {
                var handle = (IntPtr)args![0]!;
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    if (HwndSource.FromHwnd(handle)?.RootVisual is BuildingSelectionForm { IsVisible: true } form)
                    {
                        Choose(form);
                    }
                }));
            }
            try
            {
                return targetMethod.Invoke(_inner, args);
            }
            catch (TargetInvocationException exception) when (exception.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }

        private void Choose(BuildingSelectionForm form)
        {
            try
            {
                var model = form.BuildingSelectionViewModel;
                var titles = new List<string>();
                var index = -1;
                for (var i = 0; i < model.BuildingTitles.Length; i++)
                {
                    model.SelectedBuildingIndex = i;
                    var candidate = model.SelectedBuilding;
                    titles.Add($"{candidate.BuildingIndex} «{candidate.Text}»");
                    var matches = _building == null
                        ? !candidate.NotDefinedFloorsBuilding
                        : candidate.BuildingIndex.ToString() == _building.Trim() || string.Equals(candidate.Text, _building.Trim(), StringComparison.OrdinalIgnoreCase);
                    if (matches && index < 0)
                    {
                        index = i;
                    }
                }
                if (index < 0 && _building == null && titles.Count > 0)
                {
                    index = 0;
                }
                if (index < 0)
                {
                    Error = $"Здание {_building} не найдено. Есть: {string.Join(", ", titles)}";
                    form.DialogResult = false;
                    return;
                }
                model.SelectedBuildingIndex = index;
                var building = model.SelectedBuilding;
                // Напрямую, а не через view model: её сеттер переписал бы LastUsed сохранённых матриц.
                building.SelectedTransformMatrix = BuildingInsertAreaMatrix.EmptyMatrix;
                model.AllFloorModelForSelectedBuilding.IsChecked = true;
                Selected = new
                {
                    number = building.BuildingIndex,
                    title = building.Text,
                    floors = model.SelectedFloors.Select(x => x.FloorContour.RoomFloor).ToArray(),
                    floorsTotal = building.Floors.Count(),
                    matrix = "пустая: без смещения и поворота",
                    buildings = titles
                };
                form.DialogResult = true;
            }
            catch (Exception exception)
            {
                Error = "Автовыбор в окне выбора здания не удался: " + exception;
                form.DialogResult = false;
            }
        }
    }

    /// <summary>Тихо запоминает строки и диагностику из любого вызова интерфейса и ничего не показывает.
    /// Переданные действия (ссылка «Показать подробности») выполняет: они отдают диагностику такому же тихому репортеру.</summary>
    internal class Recorder : DispatchProxy
    {
        internal readonly List<OperationOutputEntry> Diagnostics = new();
        internal readonly List<string> Texts = new();

        internal static Recorder Create<T>() where T : class => (Recorder)(object)Create<T, Recorder>();

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ThrowIf.Argument.IsNull(targetMethod, nameof(targetMethod));
            foreach (var arg in args ?? Array.Empty<object?>())
            {
                switch (arg)
                {
                    case IEnumerable<OperationOutputEntry> diagnostics:
                        Diagnostics.AddRange(diagnostics);
                        break;
                    case string text:
                        Texts.Add(text);
                        break;
                    case Action action:
                        action();
                        break;
                }
            }
            var type = targetMethod.ReturnType;
            return type == typeof(void) || !type.IsValueType ? null : Activator.CreateInstance(type);
        }
    }
}
