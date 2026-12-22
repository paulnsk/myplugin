using System;
using System.IO;
using System.Linq;
using Guard;
using Nanosoft.Acad;
using Nanosoft.Acad.Interop.NativeComponent;
using Nanosoft.Acad.Net;
using Nanosoft.Studio;
using Nanosoft.Studio.Solution;
using Nanosoft.Utils;

namespace MyPlugin.HierarchyTestCommands;

//based on HierarchyTestProjectService из внешнего тестового стенда.
public sealed class HierarchyTestProjectService
{
    private readonly IAcadNetFactory _netFactory;
    private readonly IEngProjectService _engProjectService;
    private readonly ICwCadDocService _documents;

    public HierarchyTestProjectService(IAcadNetFactory netFactory, IEngProjectService engProjectService, ICwCadDocService documents)
    {
        ThrowIf.Argument.IsNull(netFactory, nameof(netFactory));
        ThrowIf.Argument.IsNull(engProjectService, nameof(engProjectService));
        ThrowIf.Argument.IsNull(documents, nameof(documents));
        _netFactory = netFactory;
        _engProjectService = engProjectService;
        _documents = documents;
    }

    internal IAcadNet? Create(string command) => Create(ProjectTypes.Electrica, CommandDirectory(command), command);

    /// <summary>Папка проекта команды CW_HIERARCHY_TEST_GENERATE_&lt;command&gt;: C:\test\&lt;command&gt;-&lt;время&gt;.</summary>
    internal static string CommandDirectory(string command) =>
        Path.Combine(HierarchyTestConstants.RootDirectory, $"{command}-{DateTime.Now:yyyyMMdd-HHmmss}");

    /// <summary>Новый проект указанного типа в новой папке directoryPath; null — пользователь не закрыл прежний.</summary>
    internal IAcadNet? Create(string projectTypeName, string directoryPath, string projectName)
    {
        ThrowIf.Argument.IsNull(projectTypeName, nameof(projectTypeName));
        ThrowIf.Argument.IsNull(directoryPath, nameof(directoryPath));
        ThrowIf.Argument.IsNull(projectName, nameof(projectName));
        var studio = global::Nanosoft.Studio.Studio.Instance;
        var workspace = studio.Workspace;
        ThrowIf.Variable.IsNull(workspace, nameof(workspace));
        if (Directory.Exists(directoryPath))
        {
            throw new InvalidOperationException($"Папка {directoryPath} уже есть: удалите её и повторите команду.");
        }

        if (workspace.IsOpened)
        {
            workspace.Close();
            if (workspace.IsOpened)
            {
                return null;
            }
        }

        var projectType = studio.PrjTypes.FirstOrDefault(x => x.Name == projectTypeName)
            ?? throw new InvalidOperationException($"Тип проекта {projectTypeName} не найден.");
        Directory.CreateDirectory(directoryPath);
        var projectPath = Path.Combine(directoryPath, projectName + ".csp");
        workspace.AddNew(projectType, projectPath);
        workspace.Create();
        workspace.SaveAs(Path.Combine(directoryPath, projectName + ".csw"));

        return AddAndActivatePlan(HierarchyTestConstants.FirstPlanName);
    }

    internal IAcadNet AddAndActivatePlan(string planName)
    {
        ThrowIf.Argument.IsNull(planName, nameof(planName));
        var project = global::Nanosoft.Studio.Studio.Instance.Workspace.Projects.Single();
        CaeProjectItemManager.CreatePlan(project, planName);
        ActivatePlan(planName);
        var net = _netFactory.NewNet();
        net.Load();
        return net;
    }

    internal void ActivatePlan(string planName)
    {
        ThrowIf.Argument.IsNull(planName, nameof(planName));
        var project = global::Nanosoft.Studio.Studio.Instance.Workspace.Projects.Single();
        var document = project.Documents.OfType<IDocument>()
            .FirstOrDefault(x => x.Text == planName)
            ?? throw new InvalidOperationException($"Не удалось найти план {planName}.");
        _engProjectService.ShowPaper(document.Path);
    }

    /// <summary>Рабочий набор и DWG всех планов: Workspace.SaveAll планы не пишет (DwgDocument.Save в продукте пустой).</summary>
    internal void SaveAll()
    {
        global::Nanosoft.Studio.Studio.Instance.Workspace.SaveAll();
        _documents.GetCurrentDwg(out var current);
        _engProjectService.GetPaperList(out var papers, out _);
        foreach (var paper in papers)
        {
            _engProjectService.ShowPaper(paper);
            if (_documents.SaveCurrentDwgAs(paper) != ErrCode.sOK)
            {
                throw new InvalidOperationException($"Не удалось сохранить план {paper}.");
            }
        }
        _engProjectService.ShowPaper(current);
    }
}
