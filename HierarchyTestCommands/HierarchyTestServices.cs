using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Evos.Api.Model.Output;
using Guard;
using Nanosoft.Acad;
using Nanosoft.Acad.Net;
using Nanosoft.Acad.Interop.NativeComponent;
using Nanosoft.CAE.Db.DatabaseProxyComponent;
using Nanosoft.CAE.Evos.Ui.TreeLog.Interfaces;
using Nanosoft.CAE.Module.BuildingModel.AreaHierarchy;
using Nanosoft.Platform.FormExtension;
using Nanosoft.Platform.PlatformIfaces;
using Nanosoft.Studio;
using Nanosoft.Studio.Utils;
using Nanosoft.Utils;
using Newtonsoft.Json;

namespace MyPlugin.HierarchyTestCommands;

// BIM-контейнер предоставляет только продуктовые сервисы; объекты стенда создаёт сам плагин.
internal sealed class HierarchyTestServices
{
    private readonly HierarchyTestProjectService _projects;
    private readonly ElectricaHierarchyTestObjectBuilder _objects;
    private readonly HierarchyTestScenePainter _painter;
    private readonly ICwCadDocService _documents;

    internal HierarchyTestServices()
    {
        _documents = CwPlatform.ResolveNotNull<ICwCadDocService>();
        _projects = new HierarchyTestProjectService(CwPlatform.ResolveNotNull<IAcadNetFactory>(), CwPlatform.ResolveNotNull<IEngProjectService>());
        var factory = CwPlatform.ResolveNotNull<IWoObjectFactory>();
        var types = CwPlatform.ResolveNotNull<IUgoTypes>();
        var ugo = CwPlatform.ResolveNotNull<IUgoBaseComponent>();
        _objects = new ElectricaHierarchyTestObjectBuilder(factory, types, ugo,
            CwPlatform.ResolveNotNull<IDatabaseProxyComponent>(), CwPlatform.ResolveNotNull<IAcadTraceManager>());
        _painter = new HierarchyTestScenePainter(factory, types, ugo, CwPlatform.ResolveNotNull<ICwCadDrawManager>(), _objects);
    }

    internal void Generate(bool withError)
    {
        if (CwPlatform.ResolveNotNull<IApplicationInformation>().ApplicationType != ApplicationTypeEnum.Electrica)
        {
            throw new InvalidOperationException("Тестовый проект иерархии создаётся в Электрике.");
        }

        var highlight = CwPlatform.ResolveNotNull<IAcadHighlightManager>();
        CwHierarchy3DTestGenerateCommand command = withError
            ? new CwHierarchyTestGenerateSampleErrorCommand(_projects, _objects, _painter, _documents, highlight)
            : new CwHierarchy3DTestGenerateCommand(_projects, _objects, _painter, _documents, highlight);
        command.Invoke();
    }

    internal void GenerateRotations()
    {
        if (CwPlatform.ResolveNotNull<IApplicationInformation>().ApplicationType != ApplicationTypeEnum.Electrica)
        {
            throw new InvalidOperationException("Демонстрация поворотов создаётся в Электрике.");
        }
        var net = _projects.Create();
        if (net == null) { return; }
        _objects.ResetForProject();
        var scene = HierarchyRotationScene.Create();
        _painter.Draw(net, scene, "План 1");
        _documents.ZoomAll();
        var secondPlan = _projects.AddAndActivatePlan("План 2");
        _painter.Draw(secondPlan, scene, "План 2");
        _documents.ZoomAll();
        var thirdPlan = _projects.AddAndActivatePlan("План 3");
        _painter.Draw(thirdPlan, scene, "План 3");
        _documents.ZoomAll();
        _projects.ActivatePlan("План 1");
        global::Nanosoft.Studio.Studio.Instance.Workspace.SaveAll();
        CwPlatform.ResolveNotNull<IAcadHighlightManager>().AcadConsolePrint(
            "\nПлан 1: ромашка. План 2: закрученная башня. План 3: Академпарк с переходом. Выгрузка — штатной командой 3D по иерархии.");
    }

    internal void GenerateBasic()
    {
        if (CwPlatform.ResolveNotNull<IApplicationInformation>().ApplicationType != ApplicationTypeEnum.Electrica)
        {
            throw new InvalidOperationException("Базовый пример иерархии создаётся в Электрике.");
        }
        var net = _projects.Create();
        if (net == null) { return; }
        _objects.ResetForProject();
        var scene = HierarchyBasicScene.Create();
        _painter.Draw(net, scene, "План 1");
        _documents.ZoomAll();
        var secondPlan = _projects.AddAndActivatePlan("План 2");
        _painter.Draw(secondPlan, scene, "План 2");
        _documents.ZoomAll();
        _projects.ActivatePlan("План 1");
        global::Nanosoft.Studio.Studio.Instance.Workspace.SaveAll();
        CwPlatform.ResolveNotNull<IAcadHighlightManager>().AcadConsolePrint(
            "\nПлан 1: территория, зона и её отдельная копия. План 2: копия зоны с отметкой +5 м. Выгрузка — штатной командой 3D по иерархии.");
    }

    internal void GeneratePsa12722() => GenerateTaskScene("PSA-12722", HierarchyPsa12722Scene.Create(),
        "кейсы рядами, над каждым — что проверять. Выгрузка — штатной командой 3D по иерархии.");

    internal void GeneratePsa12707() => GenerateTaskScene("PSA-12707", HierarchyPsa12707Scene.Create(),
        "откройте «Модель объекта»: что поменять и что произойдёт, написано в Id контуров.");

    internal void GeneratePsa12986Canal() => GenerateTaskScene("PSA-12986", HierarchyPsa12986Scene.Create(),
        "труба и короб по трассе с изломом: у отрезков одного канала совпадает SubId.");

    private void GenerateTaskScene(string task, HierarchyTestScene scene, string hint)
    {
        if (CwPlatform.ResolveNotNull<IApplicationInformation>().ApplicationType != ApplicationTypeEnum.Electrica)
        {
            throw new InvalidOperationException($"Пример {task} создаётся в Электрике.");
        }
        var net = _projects.Create();
        if (net == null) { return; }
        _objects.ResetForProject();
        _painter.Draw(net, scene, "План 1");
        _documents.ZoomAll();
        global::Nanosoft.Studio.Studio.Instance.Workspace.SaveAll();
        CwPlatform.ResolveNotNull<IAcadHighlightManager>().AcadConsolePrint($"\n{task}: {hint}");
    }

    /// <summary>Сцена с паспортом в новом каталоге directory. Открытый рабочий набор закрывает вызывающий: здесь закрытие спросит о сохранении.</summary>
    internal string GenerateScene(HierarchyTestScene scene, string directory)
    {
        ThrowIf.Argument.IsNull(scene, nameof(scene));
        ThrowIf.Argument.IsNull(directory, nameof(directory));
        if (CwPlatform.ResolveNotNull<IApplicationInformation>().ApplicationType != ApplicationTypeEnum.Electrica)
        {
            throw new InvalidOperationException("Тестовые сцены иерархии создаются в Электрике.");
        }
        var net = _projects.Create(ProjectTypes.Electrica, Path.GetDirectoryName(directory)!, Path.GetFileName(directory))
            ?? throw new InvalidOperationException("Прежний рабочий набор не закрыт.");
        _objects.ResetForProject();
        var plans = scene.Contours.Select(x => x.Plan).Prepend(HierarchyTestConstants.FirstPlanName).Distinct().ToArray();
        for (var index = 0; index < plans.Length; index++)
        {
            if (index > 0)
            {
                net = _projects.AddAndActivatePlan(plans[index]);
            }
            _painter.Draw(net, scene, plans[index]);
            _documents.ZoomAll();
        }
        _projects.ActivatePlan(HierarchyTestConstants.FirstPlanName);
        var workspace = global::Nanosoft.Studio.Studio.Instance.Workspace;
        workspace.SaveAll();
        var descriptionPath = Path.Combine(Path.GetDirectoryName(workspace.Path)!, "hierarchy-test-scene.json");
        File.WriteAllText(descriptionPath, JsonConvert.SerializeObject(scene, Formatting.Indented));
        return descriptionPath;
    }

    internal List<(string Coordinates, HierarchyTestExport Result)> ExportAllRecords() => CreateExportService().ExportAllRecords();

    internal (List<string> Summary, List<OperationOutputEntry> Diagnostics)? ValidateRecords() => CreateValidationService().ValidateRecords();

    private HierarchyTestExportService CreateExportService() => new(CwPlatform.ResolveNotNull<IHierarchy3DGenerationService>(),
        _documents, _projects, CwPlatform.ResolveNotNull<IDialogStackMessageBox>(), CwPlatform.ResolveNotNull<IDialogStack>());

    private HierarchyTestValidationService CreateValidationService() => new(CwPlatform.ResolveNotNull<IAcadNetFactory>(), _documents,
        CwPlatform.ResolveNotNull<IDialogStackMessageBox>(), CwPlatform.ResolveNotNull<IOutputLogService>());

    internal void Export(bool all)
    {
        var service = CreateExportService();
        if (all)
        {
            service.ExportAll();
        }
        else
        {
            service.Export();
        }
    }

    internal void Validate()
    {
        CreateValidationService().Validate();
    }
}
