using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Guard;
using MyPlugin.Mcp.Protocol;
using Nanosoft.Acad.Interop.NativeComponent;
using ErrCode = Nanosoft.Acad.ErrCode;
using Nanosoft.Studio.Solution;
using Nanosoft.Utils;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Teigha.DatabaseServices;
using Teigha.Geometry;
using CadApplication = HostMgd.ApplicationServices.Application;
using CadDocument = HostMgd.ApplicationServices.Document;

namespace MyPlugin.Mcp.Tools;

/// <summary>Объекты пространства модели открытого DWG в JSON-файл для числовой сверки с IFC (Tests/Ifc/ifc-vs-3d.js).</summary>
internal static class McpDwgDumpTools
{
    internal static void Register(McpToolRegistry tools)
    {
        ThrowIf.Argument.IsNull(tools, nameof(tools));
        tools.Add("dwg_entities_dump", "Объекты пространства модели открытого DWG в JSON-файл: handle, тип, слой, блок, вставка, поворот, масштаб, мировые GeometricExtents, " +
                                       "приложения XData, ключи ExtensionDictionary, атрибуты. Если рядом лежит <имя>.ids.json от hierarchy_3d_export, " +
                                       "к объекту по handle добавляется source с ifcId. В ответе только сводка.",
            new JObject
            {
                ["drawing"] = McpSchema.String("Полный путь DWG; по умолчанию текущий документ. Неоткрытый сохранённый DWG открывается на время чтения и закрывается без сохранения."),
                ["path"] = McpSchema.String("Полный путь .json; по умолчанию <DWG>.entities.json рядом с чертежом."),
                ["limit"] = McpSchema.Integer("Сколько объектов выгрузить, по умолчанию все.")
            }, Array.Empty<string>(), Dump);
        tools.Add("drawings_close", "Закрыть без сохранения открытые сохранённые DWG, которых нет среди планов открытого проекта (результаты 3D-выгрузок и т.п.). " +
                                    "Безымянные документы и планы проекта не трогает; последний документ всегда остаётся открытым и активным.",
            new JObject { ["pattern"] = McpSchema.String("Маска полного пути с * и ?, без учёта регистра: закрыть только подходящие.") },
            Array.Empty<string>(), Close);
    }

    private static object Dump(JObject args)
    {
        var drawing = args.Value<string>("drawing");
        var limit = args.Value<int?>("limit") ?? int.MaxValue;
        var open = drawing == null
            ? CadApplication.DocumentManager.MdiActiveDocument ?? throw new InvalidOperationException("Нет активного документа nanoCAD.")
            : FindOpen(Path.GetFullPath(drawing));
        if (open != null)
        {
            return WriteDump(open.Database, open.Name, args.Value<string>("path") ?? Path.ChangeExtension(open.Name, ".entities.json"), limit);
        }

        var file = Path.GetFullPath(drawing!);
        if (!File.Exists(file))
        {
            throw new ArgumentException("DWG не открыт и не найден на диске: " + file);
        }
        var service = CwPlatform.ResolveNotNull<ICwCadDocService>();
        service.GetCurrentDwg(out var before);
        if (service.OpenAcadDrawing(file) != ErrCode.sOK)
        {
            throw new InvalidOperationException("Не удалось открыть " + file);
        }
        object result;
        try
        {
            var document = FindOpen(file) ?? throw new InvalidOperationException("Открытый DWG не найден среди документов nanoCAD: " + file);
            result = WriteDump(document.Database, document.Name, args.Value<string>("path") ?? Path.ChangeExtension(file, ".entities.json"), limit);
        }
        finally
        {
            service.CloseAcadDrawing(file);
            if (!string.IsNullOrEmpty(before))
            {
                service.ActivateAcadDrawing(before);
            }
        }
        return FindOpen(file) == null ? result : throw new InvalidOperationException($"Дамп записан, но открытый для чтения {file} не закрылся.");
    }

    /// <summary>Объекты пространства модели в JSON; ids.json ищется рядом с <paramref name="drawing"/>.</summary>
    internal static object WriteDump(Database database, string drawing, string path, int limit)
    {
        ThrowIf.Argument.IsNull(database, nameof(database));
        ThrowIf.Argument.IsNull(drawing, nameof(drawing));
        ThrowIf.Argument.IsNull(path, nameof(path));
        path = Path.GetFullPath(path);
        var idsPath = McpHierarchy3DTools.IdsPath(drawing);
        var ids = File.Exists(idsPath)
            ? JsonConvert.DeserializeObject<McpHierarchy3DTools.IdRecord[]>(File.ReadAllText(idsPath), McpHierarchy3DTools.JsonSettings)!
                .Where(x => x.Handle != null).ToDictionary(x => x.Handle!, StringComparer.OrdinalIgnoreCase)
            : null;

        var entities = new List<Item>();
        var handles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var total = 0;
        using (var transaction = database.TransactionManager.StartTransaction())
        {
            var table = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
            var space = (BlockTableRecord)transaction.GetObject(table[BlockTableRecord.ModelSpace], OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                total++;
                handles.Add(id.Handle.ToString());
                if (entities.Count < limit)
                {
                    entities.Add(Describe(transaction, id, ids));
                }
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonConvert.SerializeObject(new { drawing, idsPath = ids != null ? idsPath : null, total, entities }, Formatting.Indented, McpHierarchy3DTools.JsonSettings));
        return new
        {
            path, drawing, total, written = entities.Count,
            idsPath = ids != null ? idsPath : null,
            withSource = entities.Count(x => x.Source != null),
            withIfcId = entities.Count(x => x.Source?.IfcId != null),
            sourcesWithoutEntity = ids?.Keys.Count(x => !handles.Contains(x)),
            withExtents = entities.Count(x => x.Extents != null),
            withXData = entities.Count(x => x.XData != null),
            withExtensionDictionary = entities.Count(x => x.ExtensionDictionary != null),
            errors = entities.Count(x => x.Error != null),
            byType = entities.GroupBy(x => x.Type).Select(g => new { type = g.Key, count = g.Count() }).OrderByDescending(x => x.count).ToArray()
        };
    }

    private static CadDocument? FindOpen(string file) =>
        CadApplication.DocumentManager.Cast<CadDocument>().FirstOrDefault(x => string.Equals(Path.GetFullPath(x.Name), file, StringComparison.OrdinalIgnoreCase));

    // Закрываем только неактивные документы: без активного документа IsQuiescentState ложно и MCP навсегда отвечает «CAD is busy».
    private static object Close(JObject args)
    {
        var pattern = args.Value<string>("pattern");
        var mask = pattern == null ? null : new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$", RegexOptions.IgnoreCase);
        var workspace = global::Nanosoft.Studio.Studio.Instance.Workspace;
        var plans = (workspace.IsOpened ? workspace.Projects.SelectMany(x => x.Documents.OfType<IDocument>()).Select(x => Path.GetFullPath(x.Path)) : Enumerable.Empty<string>())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = CadApplication.DocumentManager.Cast<CadDocument>().Select(x => x.Name).ToArray();
        var candidates = names.Where(x => Path.IsPathRooted(x) && File.Exists(x) && !plans.Contains(Path.GetFullPath(x)) && (mask == null || mask.IsMatch(x)))
            .ToList();
        var service = CwPlatform.ResolveNotNull<ICwCadDocService>();
        service.GetCurrentDwg(out var current);
        string? kept = null;
        if (candidates.Contains(current, StringComparer.OrdinalIgnoreCase))
        {
            var other = names.FirstOrDefault(x => !candidates.Contains(x));
            if (other == null)
            {
                kept = current;
                candidates.RemoveAll(x => string.Equals(x, current, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                service.ActivateAcadDrawing(other);
            }
        }
        foreach (var name in candidates)
        {
            service.CloseAcadDrawing(name);
        }
        var left = CadApplication.DocumentManager.Cast<CadDocument>().Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        service.GetCurrentDwg(out var active);
        return new
        {
            closed = candidates.Where(x => !left.Contains(x)).ToArray(),
            notClosed = candidates.Where(left.Contains).ToArray(),
            keptAsLast = kept,
            open = left.Count,
            active
        };
    }

    private static Item Describe(Transaction transaction, ObjectId id, IReadOnlyDictionary<string, McpHierarchy3DTools.IdRecord>? ids)
    {
        var item = new Item { Handle = id.Handle.ToString(), Type = id.ObjectClass.Name };
        if (ids != null && ids.TryGetValue(item.Handle, out var source))
        {
            item.Source = source;
        }
        try
        {
            var entity = (Entity)transaction.GetObject(id, OpenMode.ForRead);
            item.Dxf = id.ObjectClass.DxfName;
            item.Layer = entity.Layer;
            item.Extents = Extents(entity);
            if (entity is BlockReference block)
            {
                item.Block = block.Name;
                item.Position = Point(block.Position);
                item.Rotation = block.Rotation;
                item.Scale = new[] { block.ScaleFactors.X, block.ScaleFactors.Y, block.ScaleFactors.Z };
                item.Normal = new[] { block.Normal.X, block.Normal.Y, block.Normal.Z };
                item.Attributes = Attributes(transaction, block);
            }
            item.XData = XData(entity);
            item.ExtensionDictionary = Dictionary(transaction, entity.ExtensionDictionary);
        }
        catch (Exception exception)
        {
            item.Error = exception.Message;
        }
        return item;
    }

    private static double[] Point(Point3d point) => new[] { point.X, point.Y, point.Z };

    private static object? Extents(Entity entity)
    {
        try
        {
            var extents = entity.GeometricExtents;
            return new { min = Point(extents.MinPoint), max = Point(extents.MaxPoint) };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Dictionary<string, string>? Attributes(Transaction transaction, BlockReference block)
    {
        var attributes = block.AttributeCollection.Cast<ObjectId>().Select(x => (AttributeReference)transaction.GetObject(x, OpenMode.ForRead))
            .GroupBy(x => x.Tag).ToDictionary(x => x.Key, x => x.First().TextString);
        return attributes.Count > 0 ? attributes : null;
    }

    private static Dictionary<string, List<string>>? XData(Entity entity)
    {
        using var buffer = entity.XData;
        if (buffer == null)
        {
            return null;
        }
        var result = new Dictionary<string, List<string>>();
        var values = new List<string>();
        foreach (var value in buffer.AsArray())
        {
            if (value.TypeCode == (short)DxfCode.ExtendedDataRegAppName)
            {
                values = new List<string>();
                result[value.Value?.ToString() ?? ""] = values;
                continue;
            }
            values.Add(value.Value?.ToString() ?? "");
        }
        return result;
    }

    private static string[]? Dictionary(Transaction transaction, ObjectId id)
    {
        if (id.IsNull)
        {
            return null;
        }
        var dictionary = (DBDictionary)transaction.GetObject(id, OpenMode.ForRead);
        return dictionary.Cast<DBDictionaryEntry>().Select(x => x.Key).ToArray();
    }

    private sealed class Item
    {
        public string Handle = "";
        public string Type = "";
        public string? Dxf;
        public string? Layer;
        public string? Block;
        public double[]? Position;
        public double? Rotation;
        public double[]? Scale;
        public double[]? Normal;
        public object? Extents;
        public Dictionary<string, string>? Attributes;
        public Dictionary<string, List<string>>? XData;
        public string[]? ExtensionDictionary;
        public McpHierarchy3DTools.IdRecord? Source;
        public string? Error;
    }
}
