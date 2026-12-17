using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Nanosoft.Studio.Utils;
using Nanosoft.Utils;

// Модули ВК и Отопления используют внутренние описания сцен стенда иерархии.
[assembly: InternalsVisibleTo("MyPlugin.WaterSupply")]
[assembly: InternalsVisibleTo("MyPlugin.Heating")]

namespace MyPlugin;

/// <summary>Демо-проект, который строит продуктовый модуль: ядро не зависит от сборок продукта.</summary>
public interface IProductDemoGenerator
{
    /// <summary>Создать демо-проект; false — модуль такого демо не знает.</summary>
    bool Generate(string demoId, string? directory, Action<string>? log);
}

internal static class ProductModules
{
    // Модуль работающего продукта; остальные продуктовые зависимости не загружаем.
    internal static Assembly? Load()
    {
        var product = CwPlatform.ResolveNotNull<IApplicationInformation>().ApplicationType;
        var name = $"MyPlugin.{product}";
        var path = Path.Combine(Path.GetDirectoryName(typeof(ProductModules).Assembly.Location)!, name + ".dll");
        if (!File.Exists(path))
        {
            return null;
        }

        var context = AssemblyLoadContext.GetLoadContext(typeof(ProductModules).Assembly)!;
        // Повторная загрузка того же пути в контекст бросает исключение: берём уже загруженную сборку.
        return context.Assemblies.FirstOrDefault(x => x.GetName().Name == name) ?? context.LoadFromAssemblyPath(path);
    }

    internal static void GenerateDemo(string demoId, string? directory = null, Action<string>? log = null)
    {
        var assembly = Load()
            ?? throw new InvalidOperationException($"Для текущего продукта нет модуля MyPlugin с демо-проектами, а демо {demoId} — продуктовое (см. test_scenes или README).");
        var generators = assembly.GetExportedTypes()
            .Where(x => !x.IsAbstract && typeof(IProductDemoGenerator).IsAssignableFrom(x))
            .Select(x => (IProductDemoGenerator)Activator.CreateInstance(x)!).ToArray();
        if (!generators.Any(x => x.Generate(demoId, directory, log)))
        {
            throw new InvalidOperationException($"Модуль {assembly.GetName().Name} не умеет строить демо {demoId}: оно для другого продукта (см. test_scenes или README).");
        }
    }
}
