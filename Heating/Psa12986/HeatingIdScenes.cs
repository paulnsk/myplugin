using System;
using System.Collections.Generic;
using System.IO;
using MyPlugin.HierarchyTestCommands;
using Nanosoft.Acad;
using Nanosoft.Acad.Interop.NativeComponent;
using Nanosoft.Acad.Net;
using Nanosoft.Piping.Common.Base;
using Nanosoft.Studio;
using Nanosoft.Studio.Utils;
using Nanosoft.Utils.Point3d;

namespace MyPlugin.Heating.Psa12986;

/// <summary>
/// Сцены PSA-12986 в Отоплении, каждая — новый проект (по умолчанию в C:\test\Psa12986\&lt;GUID&gt;).
/// BYPASS — коллизия id у байпаса.
/// </summary>
public sealed class HeatingIdScenesGenerator : IProductDemoGenerator
{
    private const string RootDirectory = @"C:\test\Psa12986";
    private const string Plan = "План 1";
    private const double NoteHeight = 400;

    public bool Generate(string demoId, string? directory, Action<string>? log)
    {
        Action<IAcadNet, HierarchyTestContourPainter, HeatingIdObjects>? build = demoId switch
        {
            "PSA12986_BYPASS" => Bypass,
            _ => null
        };
        if (build == null)
        {
            return false;
        }
        if (CwPlatform.ResolveNotNull<IApplicationInformation>().ApplicationType != ApplicationTypeEnum.Heating)
        {
            throw new InvalidOperationException("Сцены PSA-12986 с радиатором создаются в nanoCAD BIM Отопление.");
        }

        var console = CwPlatform.ResolveNotNull<IAcadHighlightManager>();
        void Log(string line)
        {
            console.AcadConsolePrint("\n" + line);
            log?.Invoke(line);
        }
        var projects = new HierarchyTestProjectService(CwPlatform.ResolveNotNull<IAcadNetFactory>(), CwPlatform.ResolveNotNull<IEngProjectService>());
        var net = directory == null
            ? projects.Create(ProjectTypes.Heating, RootDirectory)
            : projects.Create(ProjectTypes.Heating, Path.GetDirectoryName(directory)!, Path.GetFileName(directory));
        if (net == null)
        {
            Log($"{demoId}: прежний проект не закрыт — сцена не создана.");
            return true;
        }

        var setup = HeatingIdSetup.Create();
        Log($"{demoId}: {setup.Summary}.");
        var contours = new HierarchyTestContourPainter(CwPlatform.ResolveNotNull<IWoObjectFactory>(), CwPlatform.ResolveNotNull<IUgoTypes>(),
            CwPlatform.ResolveNotNull<IUgoBaseComponent>(), CwPlatform.ResolveNotNull<ICwCadDrawManager>(), typeof(TbFloorContour));
        build(net, contours, new HeatingIdObjects(setup));
        CwPlatform.ResolveNotNull<ICwCadDocService>().ZoomAll();
        global::Nanosoft.Studio.Studio.Instance.Workspace.SaveAll();
        Log($"{demoId}: проект создан.");
        return true;
    }

    // Байпас — дочерний объект радиатора: отрезки трубы байпаса без SubId (счётчик 0, 1…) и трёхходовой кран с SubId = 0
    // под одним владельцем — байпасом.
    private static void Bypass(IAcadNet net, HierarchyTestContourPainter contours, HeatingIdObjects objects)
    {
        var zone = Draw(net, contours, Zone("БАЙПАС", "Радиатор с байпасом", 0, 0));
        objects.RadiatorWithBypass(net, new Point3d(3000, 3000, 0), "Радиатор с байпасом");
        Notes(contours, zone, "PSA-12986 · байпас: отрезок трубы байпаса (счётчик 0) и трёхходовой кран (SubId 0) —",
            "один владелец (байпас), один номер: кран получает случайный id");
    }

    private static HierarchyTestContour Zone(string key, string name, double x, double y)
    {
        var zone = HierarchyRotationScene.Rectangle(key, "Zone", Plan, x, y, 10000, 8000);
        zone.Name = name;
        zone.DrawOutline = false;
        return zone;
    }

    private static HierarchyTestContour Draw(IAcadNet net, HierarchyTestContourPainter contours, HierarchyTestContour contour)
    {
        contours.DrawContour(net, contour);
        contours.DrawCaption(contour, brief: true);
        return contour;
    }

    // Пояснение над контуром.
    private static void Notes(HierarchyTestContourPainter contours, HierarchyTestContour contour, params string[] lines) =>
        contours.Text(contour.X, contour.Y + contour.Height + 2500 + NoteHeight * 1.5 * lines.Length, NoteHeight, lines);
}
