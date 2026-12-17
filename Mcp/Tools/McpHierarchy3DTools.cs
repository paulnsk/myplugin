using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Evos.Api.Model.Output;
using Guard;
using MyPlugin.Mcp.Protocol;
using Nanosoft.Acad;
using Nanosoft.Acad.BuildingModel;
using Nanosoft.Acad.Interop.NativeComponent;
using Nanosoft.CAE.ChecksLib;
using Nanosoft.CAE.ChecksLib.Checks;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy.Diagnostics;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy.Models;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy.Selection;
using Nanosoft.Platform.PlatformIfaces;
using Nanosoft.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using CadApplication = HostMgd.ApplicationServices.Application;

namespace MyPlugin.Mcp.Tools;

/// <summary>
/// Штатная 3D-выгрузка по иерархии без окон: узел выбирается целиком, проверка сети и сообщения перехватываются.
/// Рядом с DWG пишется &lt;имя&gt;.ids.json: handle объекта 3D и id, который получит тот же объект модели в IFC.
/// </summary>
internal sealed class McpHierarchy3DTools
{
    private static readonly FieldInfo ViewCache = typeof(BuildingModelObjectDwgViewCreator).GetField("_viewCache", BindingFlags.Instance | BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("Перехват устарел: нет BuildingModelObjectDwgViewCreator._viewCache.");
    private readonly McpCadContext _context;

    internal McpHierarchy3DTools(McpCadContext context)
    {
        ThrowIf.Argument.IsNull(context, nameof(context));
        _context = context;
    }

    internal void Register(McpToolRegistry tools)
    {
        ThrowIf.Argument.IsNull(tools, nameof(tools));
        tools.Add("hierarchy_3d_export", "Штатная 3D-выгрузка по иерархии (CW_GEN_MODEL) без окон: узел целиком, useFloorAbsoluteHeight=true, как у IFC. " +
                                         "Новый DWG сохраняется в path; рядом <имя>.ids.json — handle объекта 3D и его будущий GlobalId в IFC, " +
                                         "и <имя>.dump.json — дамп объектов как у dwg_entities_dump. Созданный чертёж закрывается без сохранения. " +
                                         "Окно проверки сети заменено её тихим прогоном (ошибки в precheck, выгрузка продолжается).",
            new JObject
            {
                ["path"] = McpSchema.String("Полный путь .dwg; существующий файл перезаписывается."),
                ["root"] = McpSchema.String("Ключ узла из ifc_hierarchy_roots, например Building:1. Можно опустить, если корень один.")
            }, new[] { "path" }, Export, changesModel: true);
    }

    internal static readonly JsonSerializerSettings JsonSettings = new() { ContractResolver = new DefaultContractResolver { NamingStrategy = new CamelCaseNamingStrategy() } };

    internal static string IdsPath(string drawing) => Path.ChangeExtension(drawing, ".ids.json");

    private static string DumpPath(string drawing) => Path.ChangeExtension(drawing, ".dump.json");

    private object Export(JObject args)
    {
        _context.RequireProject();
        var path = Path.GetFullPath(args.Value<string>("path")!);
        if (!string.Equals(Path.GetExtension(path), ".dwg", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Нужен путь с расширением .dwg.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Delete(path);
        File.Delete(IdsPath(path));
        File.Delete(DumpPath(path));

        var generation = CwPlatform.ResolveNotNull<IHierarchy3DGenerationService>();
        var documents = _context.Documents;
        documents.GetCurrentDwg(out var before);
        var selection = new McpIfcTools.WholeNodeSelection(args.Value<string>("root"));
        var reporter = McpIfcTools.Recorder.Create<IAreaHierarchyDiagnosticsReporter>();
        var messageBox = McpIfcTools.Recorder.Create<IDialogStackMessageBox>();
        var commands = McpIfcTools.Recorder.Create<IAcadCmdService>();
        var precheck = new SilentPrecheck();
        var objects = new RecordingObjectsProvider((IAreaObjectsProvider)McpIfcTools.FindField(generation.GetType(), "_objectsProvider").GetValue(generation)!);
        McpIfcTools.WithFields(generation, new Dictionary<string, object>
        {
            ["_selectionService"] = selection,
            ["_diagnosticsReporter"] = reporter,
            ["_messageBox"] = messageBox,
            ["_acadCmdService"] = commands,
            ["_preconditionCheckService"] = precheck,
            ["_objectsProvider"] = objects
        }, () =>
        {
            generation.Generate(useFloorAbsoluteHeight: true);
            return true;
        });
        if (selection.Error != null)
        {
            throw new ArgumentException(selection.Error);
        }

        documents.GetCurrentDwg(out var after);
        // Ошибка после создания чертежа (исключение генератора) оставляет недостроенный безымянный DWG: его не сохраняем.
        var created = objects.Objects is { Count: > 0 } && !string.Equals(before, after, StringComparison.OrdinalIgnoreCase)
                      && reporter.Diagnostics.All(x => x.Level != OutputLevel.Error);
        var ids = created ? Ids(objects.Objects!) : Array.Empty<IdRecord>();
        object? dump = null;
        var closed = false;
        // Чертёж создан этим вызовом (в том числе недостроенный): дамп из памяти и закрытие, иначе за прогон копятся десятки открытых 3D.
        if (!string.Equals(before, after, StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                if (created)
                {
                    if (documents.SaveCurrentDwgAs(path) != ErrCode.sOK)
                    {
                        throw new InvalidOperationException($"Не удалось сохранить результат: {path}");
                    }
                    File.WriteAllText(IdsPath(path), JsonConvert.SerializeObject(ids, Formatting.Indented, JsonSettings));
                    // SaveCurrentDwgAs пишет базу на диск, не переименовывая документ: handle в памяти и в файле совпадают.
                    var document = CadApplication.DocumentManager.MdiActiveDocument ?? throw new InvalidOperationException("Нет активного документа nanoCAD.");
                    dump = McpDwgDumpTools.WriteDump(document.Database, path, DumpPath(path), int.MaxValue);
                }
            }
            finally
            {
                // Закрываем только свой документ; активным снова становится исходный, так что активный документ остаётся.
                documents.CloseCurrentDwg();
                if (!string.IsNullOrEmpty(before))
                {
                    documents.ActivateAcadDrawing(before);
                }
            }
            documents.GetCurrentDwg(out var current);
            closed = !string.Equals(current, after, StringComparison.OrdinalIgnoreCase);
        }

        return new
        {
            written = created,
            path = created ? path : null,
            idsPath = created ? IdsPath(path) : null,
            dumpPath = dump != null ? DumpPath(path) : null,
            closed,
            dump,
            root = selection.Selected,
            useFloorAbsoluteHeight = objects.UseFloorAbsoluteHeight,
            mergeFittings = objects.MergeFittings,
            modelObjects = objects.Objects?.Count,
            withHandle = ids.Count(x => x.Handle != null),
            withIfcId = ids.Count(x => x.IfcId != null),
            notInIfc = ids.Where(x => x.NotInIfc != null).GroupBy(x => x.NotInIfc!).ToDictionary(x => x.Key, x => x.Count()),
            note = created ? null : "DWG не создан: сеть с ошибками УГО (queuedCommands), ошибки иерархии/модели (diagnostics) или нет объектов (messages).",
            precheck = precheck.Errors,
            queuedCommands = commands.Texts.ToArray(),
            diagnostics = reporter.Diagnostics.Select(x => new { level = x.Level.ToString(), message = x.Message }).ToArray(),
            messages = messageBox.Texts.ToArray()
        };
    }

    // Повторяет нумерацию IfcObjectFactory.CreateModelObjectId и фильтры HierarchyIfcGenerator в порядке выдачи объектов.
    private static IdRecord[] Ids(IReadOnlyList<ModelObjectWithPlanObject> objects)
    {
        var counters = new Dictionary<GlobalId, int>();
        var issued = new HashSet<Guid>();
        return objects.Select(item =>
        {
            var model = item.ModelObject;
            var subId = (model.PropertiesObject as IBuildingModelObjectSubId)?.SubId;
            var record = new IdRecord
            {
                Handle = Handle(model),
                Owner = model.Owner.ToGuid(),
                SubId = subId,
                Model = model.GetType().Name,
                Properties = model.PropertiesObject?.GetType().Name,
                Plan = item.PlanObject.GetType().Name,
                Title = item.PlanObject.TitleName,
                NotInIfc = model is RoomElementModel ? "RoomElementModel"
                    : model is IExcludedFromModelExport { ExcludeFromModelExport: true } ? "ExcludeFromModelExport"
                    : model.Virtual ? "Virtual" : null
            };
            if (record.NotInIfc != null)
            {
                return record;
            }
            if (subId == null)
            {
                counters.TryGetValue(model.Owner, out var counter);
                counters[model.Owner] = counter + 1;
                record.Counter = counter;
            }
            var id = model.Owner.ToGuid(subId ?? record.Counter);
            var collided = !issued.Add(id);
            record.IfcId = (model.PropertiesObject as IIfcGlobalIdProvider)?.IfcGlobalId ?? (collided ? null : id);
            record.NotInIfc = record.IfcId == null ? "коллизия id: в IFC случайный" : null;
            return record;
        }).ToArray();
    }

    private static string? Handle(IBuildingModelObject model)
    {
        if (model.ViewCreator is not BuildingModelObjectDwgViewCreator creator)
        {
            return null;
        }
        var cache = (Dictionary<IBuildingModelObject, IBuildingModelObjectDwgView>)ViewCache.GetValue(creator)!;
        if (!cache.TryGetValue(model, out var view))
        {
            return null;
        }
        var handle = view.AcId.handle;
        return ((ulong)handle.high << 32 | handle.low).ToString("X");
    }

    internal sealed class IdRecord
    {
        public string? Handle;
        public Guid? IfcId;
        public string? NotInIfc;
        public Guid Owner;
        public int? SubId;
        public int? Counter;
        public string Model = "";
        public string? Properties;
        public string Plan = "";
        public string? Title;
    }

    /// <summary>Проверки сети из Cae3dPreconditionCheckService без окна: ошибки запоминает и продолжает, как кнопка «Продолжить».</summary>
    private sealed class SilentPrecheck : ICae3dPreconditionCheckService
    {
        internal readonly List<string> Errors = new();

        public bool PreCheckNet(IAcadNet net)
        {
            ThrowIf.Argument.IsNull(net, nameof(net));
            foreach (var check in new CaeBaseCheck[] { new CaeTrace180TurnCheck(net), new CaeOnePlaneCheck(net) })
            {
                check.DoCheck();
                if (check.CountErrorObject > 0)
                {
                    Errors.Add($"{check.NameOfCheck}: {check.CountErrorObject}");
                }
            }
            return true;
        }
    }

    internal sealed class RecordingObjectsProvider : IAreaObjectsProvider
    {
        private readonly IAreaObjectsProvider _inner;
        internal IReadOnlyList<ModelObjectWithPlanObject>? Objects;
        internal bool? UseFloorAbsoluteHeight;
        internal bool? MergeFittings;

        internal RecordingObjectsProvider(IAreaObjectsProvider inner)
        {
            ThrowIf.Argument.IsNull(inner, nameof(inner));
            _inner = inner;
        }

        public OperationResult<IReadOnlyList<ModelObjectWithPlanObject>> GetAllObjectsFromArea(AreaHierarchyModel model, AreaHierarchyNode rootArea, BuildingModelContext context) =>
            _inner.GetAllObjectsFromArea(model, rootArea, context);

        public OperationResult<AreaSelectionObjects> GetAllObjectsFromSelection(AreaHierarchyModel model, HierarchySelection selection,
            bool useFloorAbsoluteHeight, BuildingModelContext context)
        {
            ThrowIf.Argument.IsNull(context, nameof(context));
            UseFloorAbsoluteHeight = useFloorAbsoluteHeight;
            MergeFittings = context.MergeFittingsIntoSingleElement;
            var result = _inner.GetAllObjectsFromSelection(model, selection, useFloorAbsoluteHeight, context);
            Objects = result.Value?.Objects;
            return result;
        }
    }
}
