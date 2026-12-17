using System;
using System.IO;
using System.Reflection;
using System.Windows;
using MyPlugin.HierarchyTestCommands;
using MyPlugin.Mcp;
using MyPlugin.ModelObjectIds;
using Teigha.Runtime;

namespace MyPlugin;

public class PluginCommands
{
    private static readonly Lazy<HierarchyTestServices> Tests = new(() => new HierarchyTestServices());

    [CommandMethod("CW_MYPLUGIN_VERSION", CommandFlags.Session)]
    public void ShowVersion()
    {
        var version = typeof(PluginCommands).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        MessageBox.Show(version, "MyPlugin");
    }

    [CommandMethod("CW_MCP_START", CommandFlags.Session)]
    public void StartMcp() => Run(McpRuntime.Start);

    [CommandMethod("CW_MCP_STOP", CommandFlags.Session)]
    public void StopMcp() => Run(McpRuntime.Stop);

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_SAMPLE", CommandFlags.Session)]
    public void GenerateSample() => Run(() => Tests.Value.Generate(false));

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_SAMPLE_ERROR", CommandFlags.Session)]
    public void GenerateSampleError() => Run(() => Tests.Value.Generate(true));

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_ROTATIONS", CommandFlags.Session)]
    public void GenerateRotations() => Run(() => Tests.Value.GenerateRotations());

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_BASIC", CommandFlags.Session)]
    public void GenerateBasic() => Run(() => Tests.Value.GenerateBasic());

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_PSA12722", CommandFlags.Session)]
    public void GeneratePsa12722() => Run(() => Tests.Value.GeneratePsa12722());

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_PSA12707", CommandFlags.Session)]
    public void GeneratePsa12707() => Run(() => Tests.Value.GeneratePsa12707());

    // Демо ВК строит модуль MyPlugin.WaterSupply; запускать в nanoCAD BIM ВК.
    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_PSA12661_OLD", CommandFlags.Session)]
    public void GeneratePsa12661Old() => Run(() => ProductModules.GenerateDemo("PSA12661_OLD"));

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_PSA12816_ERROR_LOOP", CommandFlags.Session)]
    public void GeneratePsa12816ErrorLoop() => Run(() => ProductModules.GenerateDemo("PSA12816_ERROR_LOOP"));

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_PSA12661_BOILER", CommandFlags.Session)]
    public void GeneratePsa12661Boiler() => Run(() => ProductModules.GenerateDemo("PSA12661_BOILER"));

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_PSA12661_NO_FLOORS", CommandFlags.Session)]
    public void GeneratePsa12661NoFloors() => Run(() => ProductModules.GenerateDemo("PSA12661_NO_FLOORS"));

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_PSA12816_AUTOTEST", CommandFlags.Session)]
    public void GeneratePsa12816AutoTest() => Run(() => ProductModules.GenerateDemo("PSA12816_AUTOTEST"));

    // PSA-12986: сцена коллизий id, сразу выгрузка IFC в память и окно отчёта. Канал — в Электрике, байпас и радиатор — в Отоплении.
    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_PSA12986_CANAL", CommandFlags.Session)]
    public void GeneratePsa12986Canal() => Run(() =>
    {
        Tests.Value.GeneratePsa12986Canal();
        ModelObjectIdCommands.Show("psa12986_canal");
    });

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_PSA12986_BYPASS", CommandFlags.Session)]
    public void GeneratePsa12986Bypass() => Run(() => ModelObjectIdCommands.GenerateDemo("psa12986_bypass", "PSA12986_BYPASS"));

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE_PSA12986_RADIATOR", CommandFlags.Session)]
    public void GeneratePsa12986Radiator() => Run(() => ModelObjectIdCommands.GenerateDemo("psa12986_radiator", "PSA12986_RADIATOR"));

    // Отчёт об id объектов модели по открытому проекту: выгрузка IFC в память каждого верхнего узла и его потомков.
    [CommandMethod("CW_IFC_MODEL_OBJECT_IDS", CommandFlags.Session)]
    public void ShowModelObjectIds() => Run(() => ModelObjectIdCommands.Show(Path.GetFileNameWithoutExtension(global::Nanosoft.Studio.Studio.Instance.Workspace.Path ?? "")));

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE3D", CommandFlags.Session)]
    public void Generate3D() => Run(() => Tests.Value.Export(false));

    [CommandMethod("CW_HIERARCHY_TEST_GENERATE3D_ALL", CommandFlags.Session)]
    public void Generate3DAll() => Run(() => Tests.Value.Export(true));

    [CommandMethod("CW_HIERARCHY_TEST_VALIDATE", CommandFlags.Session)]
    public void Validate() => Run(() => Tests.Value.Validate());

    private static void Run(Action action)
    {
        try
        {
            action();
        }
        catch (System.Exception exception)
        {
            MessageBox.Show(exception.ToString(), "MyPlugin — ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
