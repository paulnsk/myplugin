using System;
using System.Collections.Generic;
using System.Linq;
using Evos.Api.Model.Output;
using MyPlugin.Mcp.Tools;
using Nanosoft.Acad;
using Nanosoft.Acad.BuildingModel;
using Nanosoft.Acad.Net;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy.Models;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy.Processors.Builder;
using Nanosoft.Utils;

namespace MyPlugin.ModelObjectIds;

/// <summary>
/// Какие id получили объекты модели в настоящей выгрузке IFC (в память). Объект модели и элемент IFC сопоставляются
/// по порядку: выгрузка создаёт по элементу на каждый невиртуальный объект, переданный фабрике IFC, и номера STEP растут.
/// Id части выводится из владельца, если GlobalId = Owner.ToGuid(n), у вертикальных каналов — из IdOwner; иначе он случайный (повтор id IFC заменяет Guid.NewGuid()).
/// </summary>
internal sealed class ModelObjectIdReport
{
    internal const string Random = "случайный id";
    internal const string EmptyOwner = "пустой владелец";
    internal const string Duplicate = "дубль id";
    internal const string Unstable = "нестабилен";

    private ModelObjectIdReport(IReadOnlyList<IdExport> exports, IReadOnlyList<IdPlanObject> objects)
    {
        Exports = exports;
        Objects = objects;
        // Владелец — объект, от AcId которого строится id; у пустого владельца все части одной группой: у них общий счётчик.
        Owners = objects.SelectMany(x => x.Parts).GroupBy(x => x.Owner)
            .Select(g => new IdOwner(g.Key, g.First().OwnerType, g.ToArray()))
            .OrderBy(x => x.HasProblems ? 0 : 1).ToArray();
    }

    internal IReadOnlyList<IdExport> Exports { get; }

    /// <summary>Объекты плана с частями из всех выгрузок; сначала объекты с проблемами.</summary>
    internal IReadOnlyList<IdPlanObject> Objects { get; }

    internal IEnumerable<IdPart> Parts => Objects.SelectMany(x => x.Parts);

    internal IEnumerable<IdPlanObject> ProblemObjects => Objects.Where(x => x.HasProblems);

    /// <summary>Части по владельцам; сначала владельцы с проблемами.</summary>
    internal IReadOnlyList<IdOwner> Owners { get; }

    /// <summary>Выгрузить каждый узел; без узлов — каждый верхний узел и его прямых потомков, чтобы было что сравнить.</summary>
    internal static ModelObjectIdReport Build(IReadOnlyList<string>? roots)
    {
        roots ??= DefaultRoots();
        var net = CwPlatform.ResolveNotNull<IAcadNetFactory>().NewNet();
        var exports = new List<IdExport>();
        var objects = new Dictionary<GlobalId, IdPlanObject>();
        foreach (var root in roots)
        {
            exports.Add(Export(net, root, objects));
        }
        // Одна и та же часть в разных выгрузках должна получить один id.
        foreach (var same in objects.Values.SelectMany(x => x.Parts).GroupBy(x => x.Key).Where(g => g.Select(x => x.Id).Distinct().Count() > 1))
        {
            foreach (var part in same)
            {
                part.Problems.Add(Unstable);
            }
        }
        return new ModelObjectIdReport(exports, objects.Values.OrderBy(x => x.HasProblems ? 0 : 1).ToArray());
    }

    private static IReadOnlyList<string> DefaultRoots()
    {
        var net = CwPlatform.ResolveNotNull<IAcadNetFactory>().NewNet();
        net.Load();
        var model = CwPlatform.ResolveNotNull<IAreaHierarchyBuilder>().Build(net, new List<OperationOutputEntry>());
        return McpIfcTools.Nodes(model.Items).SelectMany(x => McpIfcTools.Nodes(x.Children).Prepend(x)).Select(McpIfcTools.Key).ToArray();
    }

    private static IdExport Export(IAcadNet net, string root, Dictionary<GlobalId, IdPlanObject> objects)
    {
        McpHierarchy3DTools.RecordingObjectsProvider? provider = null;
        McpIfcTools.CallRecorder? factory = null;
        var export = McpIfcTools.HierarchyExport.Run(root, "model-object-ids.ifc", (command, replacements) =>
        {
            provider = new McpHierarchy3DTools.RecordingObjectsProvider(
                (IAreaObjectsProvider)McpIfcTools.FindField(command.GetType(), "_objectsProvider").GetValue(command)!);
            replacements["_objectsProvider"] = provider;
            var field = McpIfcTools.FindField(command.GetType(), "_objectsFactory");
            factory = McpIfcTools.CallRecorder.Create(field.FieldType, field.GetValue(command)!);
            replacements["_objectsFactory"] = factory;
        });
        var messages = export.Messages.SelectMany(x => x.Texts)
            .Concat(export.Reporter.Diagnostics.Where(x => x.Level == OutputLevel.Error).Select(x => x.Message)).ToArray();
        if (export.Bytes == null)
        {
            return new IdExport(root, 0, 0, "IFC не выгружен.", messages);
        }

        var products = IfcProducts.Read(export.Bytes);
        // Объект модели — аргумент вызова создания элемента; виртуальные фабрика пропускает, элемента IFC у них нет.
        var modelObjects = factory!.Calls.SelectMany(x => x.OfType<IBuildingModelObject>()).Where(x => !x.Virtual).ToArray();
        if (modelObjects.Length != products.Count)
        {
            return new IdExport(root, modelObjects.Length, products.Count,
                $"Объектов модели {modelObjects.Length}, элементов IFC {products.Count}: сопоставить по порядку нельзя (ошибка создания элемента?).", messages);
        }

        var plans = provider!.Objects!.ToDictionary<ModelObjectWithPlanObject, IBuildingModelObject, IAcadObject>(x => x.ModelObject, x => x.PlanObject,
            ReferenceEqualityComparer.Instance);
        var repeated = products.GroupBy(x => x.GlobalId).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        var ordinals = new Dictionary<string, int>();
        for (var i = 0; i < products.Count; i++)
        {
            var model = modelObjects[i];
            var product = products[i];
            var plan = plans[model];
            if (!objects.TryGetValue(plan.AcId, out var planObject))
            {
                planObject = new IdPlanObject(plan.AcId, plan.GetType().Name, plan.TitleName);
                objects.Add(plan.AcId, planObject);
            }
            var subId = (model.PropertiesObject as IBuildingModelObjectSubId)?.SubId;
            var properties = model.PropertiesObject?.GetType().Name;
            var kind = $"{plan.AcId}|{model.GetType().Name}|{properties}|{subId}";
            ordinals[kind] = ordinals.GetValueOrDefault(kind) + 1;
            var bytes = product.Id.ToByteArray();
            var derived = GlobalId.FromGuid(product.Id) == ((model as VerticalCanalElementModel)?.IdOwner ?? model.Owner);
            var part = new IdPart(planObject, root, model.GetType().Name, properties, subId, Handle(model.Owner),
                model.Owner.IsNull ? "" : net.OpenObject(model.Owner)?.GetType().Name ?? "не открылся",
                product.Type, product.Id, derived ? BitConverter.ToInt32(bytes, 12) : null, $"{kind}|{ordinals[kind]}");
            if (!derived)
            {
                part.Problems.Add(Random);
            }
            if (model.Owner.IsNull)
            {
                part.Problems.Add(EmptyOwner);
            }
            if (repeated.Contains(product.GlobalId))
            {
                part.Problems.Add(Duplicate);
            }
            planObject.Parts.Add(part);
        }
        return new IdExport(root, modelObjects.Length, products.Count, null, messages);
    }

    // Handle DWG в шестнадцатеричном виде, как его показывает nanoCAD.
    internal static string Handle(GlobalId id) => id.IsNull ? "пустой" : id.handle.low.ToString("X");

    /// <summary>Сводка и части по владельцам для ответа MCP и файла отчёта: all — все владельцы, иначе только проблемные, не больше limit.</summary>
    internal object Describe(bool all, int limit)
    {
        var problems = Parts.Where(x => x.Problems.Count > 0).ToArray();
        return new
        {
            verdict = Verdict(),
            ok = problems.Length == 0 && Exports.All(x => x.Error == null),
            exports = Exports.Select(x => new { root = x.Root, modelObjects = x.ModelObjects, ifcElements = x.IfcElements, error = x.Error, messages = x.Messages }).ToArray(),
            summary = new
            {
                parts = Parts.Count(),
                planObjects = Objects.Count,
                owners = Owners.Count,
                problemOwners = Owners.Count(x => x.HasProblems),
                problemParts = problems.Length,
                byProblem = problems.SelectMany(x => x.Problems).GroupBy(x => x).Select(g => new { problem = g.Key, parts = g.Count() }).ToArray(),
                byOwnerType = problems.GroupBy(x => x.OwnerType).Select(g => new { ownerType = g.Key, parts = g.Count() }).ToArray()
            },
            owners = (all ? Owners : Owners.Where(x => x.HasProblems).Take(limit)).Select(x => new
            {
                owner = x.Owner, ownerType = x.OwnerType, ownerName = x.Name, problem = x.HasProblems,
                parts = x.Parts.Select(p => new
                {
                    plan = new { handle = Handle(p.Plan.AcId), type = p.Plan.Type, title = p.Plan.Title },
                    export = p.Export, name = p.Name, model = p.Model, properties = p.Properties, subId = p.SubId,
                    number = p.Number, id = p.Id, ifcType = p.IfcType, problems = p.Problems
                }).ToArray()
            }).ToArray()
        };
    }

    internal string Verdict()
    {
        if (Exports.Any(x => x.Error != null))
        {
            return "Не все выгрузки IFC удались: " + string.Join("; ", Exports.Where(x => x.Error != null).Select(x => $"{x.Root}: {x.Error}"));
        }
        var problems = Parts.Where(x => x.Problems.Count > 0).ToArray();
        return problems.Length == 0
            ? $"Проблем нет: все {Parts.Count()} частей получили id от своего владельца, одинаковые во всех выгрузках ({Exports.Count})."
            : $"Проблемы у {Owners.Count(x => x.HasProblems)} владельцев, частей {problems.Length}: " +
              string.Join(", ", problems.SelectMany(x => x.Problems).GroupBy(x => x).Select(g => $"{g.Key} — {g.Count()}")) + ".";
    }

    // Человеческие названия частей и владельцев; неизвестные — по имени класса.
    internal static string PartName(string model, string? properties, bool emptyOwner) => properties switch
    {
        "TbTraceThreadExProperties" => "отрезок трубы",
        "ChokeExProperties" => "штуцер радиатора",
        "MaevskiTapPipeModelObject" => "подводка крана Маевского",
        "BypassExProperties" => "отрезок трубы байпаса",
        "BypassTapModelObject" => "трёхходовой кран байпаса",
        not null when properties.StartsWith("ScsCanalGeomInfo", StringComparison.Ordinal) => "прямой отрезок канала",
        _ => model switch
        {
            "TubeModel" when emptyOwner => "удлинитель резьбы",
            "TubeModel" => "отрезок трубы",
            "ElementModel" => "корпус",
            "TbFixtureElementModel" => "кран",
            _ => model
        }
    };

    internal static string OwnerName(string type) => type switch
    {
        "" => "без владельца",
        "TbTraceThread" => "нить трубопровода",
        "TbTrace" => "трубопровод",
        "Choke" => "штуцер",
        "Radiator" => "радиатор",
        "HtRadiatorFixtures" => "кран радиатора",
        "Bypass" => "байпас",
        "ScsTrace" => "трасса",
        "ScsTubeCanal" => "канал-труба",
        "ScsCabelCanal" => "канал-короб",
        "ScsGutterCanal" => "канал-лоток",
        _ => type
    };
}

/// <summary>Владелец id и его части из всех выгрузок.</summary>
internal sealed class IdOwner
{
    internal IdOwner(string owner, string ownerType, IReadOnlyList<IdPart> parts)
    {
        Owner = owner;
        OwnerType = ownerType;
        Parts = parts;
    }

    internal string Owner { get; }
    internal string OwnerType { get; }
    internal string Name => ModelObjectIdReport.OwnerName(OwnerType);
    internal IReadOnlyList<IdPart> Parts { get; }
    internal bool HasProblems => Parts.Any(x => x.Problems.Count > 0);
}

internal sealed record IdExport(string Root, int ModelObjects, int IfcElements, string? Error, string[] Messages);

/// <summary>Объект плана, из которого построены части (объекты модели).</summary>
internal sealed class IdPlanObject
{
    internal IdPlanObject(GlobalId acId, string type, string title)
    {
        AcId = acId;
        Type = type;
        Title = title;
    }

    internal GlobalId AcId { get; }
    internal string Type { get; }
    internal string Title { get; }
    internal List<IdPart> Parts { get; } = new();
    internal bool HasProblems => Parts.Any(x => x.Problems.Count > 0);
}

/// <summary>Объект модели и id его элемента в одной выгрузке. Number — номер в id, если id выведен из владельца.</summary>
internal sealed class IdPart
{
    internal IdPart(IdPlanObject plan, string export, string model, string? properties, int? subId, string owner, string ownerType, string ifcType, Guid id,
        int? number, string key)
    {
        Plan = plan;
        Export = export;
        Model = model;
        Properties = properties;
        SubId = subId;
        Owner = owner;
        OwnerType = ownerType;
        IfcType = ifcType;
        Id = id;
        Number = number;
        Key = key;
    }

    internal IdPlanObject Plan { get; }
    internal string Export { get; }
    internal string Name => ModelObjectIdReport.PartName(Model, Properties, OwnerType.Length == 0);
    internal string Model { get; }
    internal string? Properties { get; }
    internal int? SubId { get; }
    internal string Owner { get; }
    internal string OwnerType { get; }
    internal string IfcType { get; }
    internal Guid Id { get; }
    internal int? Number { get; }
    /// <summary>Одна и та же часть в разных выгрузках: объект плана, классы, SubId и порядковый номер среди таких же.</summary>
    internal string Key { get; }
    internal List<string> Problems { get; } = new();
}
