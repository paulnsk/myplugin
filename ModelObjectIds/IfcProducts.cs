using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MyPlugin.ModelObjectIds;

/// <summary>Элемент выгрузки IFC: то, что выгрузка создала из одного объекта модели.</summary>
internal sealed record IfcProduct(int Label, string Type, string GlobalId, Guid Id);

/// <summary>
/// Элементы IFC (STEP) в порядке создания. Элементы — то, что лежит в пространственной структуре
/// (IfcRelContainedInSpatialStructure) или вложено в другой элемент (IfcRelNests); сами здания и этажи туда не входят.
/// </summary>
internal static class IfcProducts
{
    private const string Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";
    private static readonly Regex Entity = new(@"^#(\d+)\s*=\s*([A-Z0-9_]+)\((.*)\);\s*$", RegexOptions.Multiline);
    private static readonly Regex Reference = new(@"#(\d+)");

    internal static IReadOnlyList<IfcProduct> Read(byte[] step)
    {
        var entities = Entity.Matches(Encoding.Latin1.GetString(step))
            .ToDictionary(m => int.Parse(m.Groups[1].Value), m => (Type: m.Groups[2].Value, Body: m.Groups[3].Value));
        var labels = new HashSet<int>();
        foreach (var (type, body) in entities.Values)
        {
            // Связанные элементы: RelatedElements у IfcRelContainedInSpatialStructure, RelatedObjects у IfcRelNests.
            var related = type switch
            {
                "IFCRELCONTAINEDINSPATIALSTRUCTURE" => 4,
                "IFCRELNESTS" => 5,
                _ => -1
            };
            if (related >= 0)
            {
                labels.UnionWith(Reference.Matches(Arguments(body)[related]).Select(x => int.Parse(x.Groups[1].Value)));
            }
        }
        return labels.OrderBy(x => x).Select(label =>
        {
            var globalId = Arguments(entities[label].Body)[0].Trim('\'');
            return new IfcProduct(label, entities[label].Type, globalId, ToGuid(globalId));
        }).ToArray();
    }

    // Аргументы верхнего уровня: запятые внутри строк и вложенных списков не делят.
    private static List<string> Arguments(string body)
    {
        var result = new List<string>();
        var depth = 0;
        var quoted = false;
        var start = 0;
        for (var i = 0; i < body.Length; i++)
        {
            switch (body[i])
            {
                case '\'':
                    quoted = !quoted;
                    break;
                case '(' when !quoted:
                    depth++;
                    break;
                case ')' when !quoted:
                    depth--;
                    break;
                case ',' when !quoted && depth == 0:
                    result.Add(body[start..i]);
                    start = i + 1;
                    break;
            }
        }
        result.Add(body[start..]);
        return result;
    }

    // Обратное к Xbim IfcGloballyUniqueId.ConvertToBase64: 2 + 5 × 4 знака по 6 бит.
    private static Guid ToGuid(string globalId)
    {
        var numbers = new long[6];
        var position = 0;
        for (var i = 0; i < numbers.Length; i++)
        {
            for (var digits = i == 0 ? 2 : 4; digits > 0; digits--)
            {
                numbers[i] = numbers[i] * 64 + Alphabet.IndexOf(globalId[position++]);
            }
        }
        var first = (uint)(numbers[0] << 24 | numbers[1]);
        var second = (ushort)(numbers[2] >> 8);
        var third = (ushort)((numbers[2] & 0xFF) << 8 | numbers[3] >> 16);
        return new Guid(first, second, third, (byte)(numbers[3] >> 8), (byte)numbers[3],
            (byte)(numbers[4] >> 16), (byte)(numbers[4] >> 8), (byte)numbers[4],
            (byte)(numbers[5] >> 16), (byte)(numbers[5] >> 8), (byte)numbers[5]);
    }
}
