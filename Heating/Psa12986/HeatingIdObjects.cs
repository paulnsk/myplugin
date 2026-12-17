using System;
using System.Collections.Generic;
using System.Linq;
using Nanosoft.Acad;
using Nanosoft.Acad.Events;
using Nanosoft.Acad.Net;
using Nanosoft.Heating.DB.DbObjects;
using Nanosoft.Heating.Nets.Radiators;
using Nanosoft.Piping.Common.Ifaces;
using Nanosoft.Piping.Common.Pipes;
using Nanosoft.PipingDB.Valves;
using Nanosoft.Utils.Point3d;

namespace MyPlugin.Heating.Psa12986;

/// <summary>
/// Радиатор с обвязкой справа (два правых штуцера) и, по выбору, байпасом с трёхходовым краном и краном Маевского;
/// труба Т1/Т2 от штуцеров со свободным концом — к ней строятся удлинители резьбы.
/// </summary>
internal sealed class HeatingIdObjects
{
    private const double PipeHeight = 300;

    private readonly HeatingIdSetup _setup;
    private readonly IWoObjectFactory _factory = CwPlatform.ResolveNotNull<IWoObjectFactory>();
    private readonly IUgoTypes _ugoTypes = CwPlatform.ResolveNotNull<IUgoTypes>();
    private readonly IUgoBaseComponent _ugoBase = CwPlatform.ResolveNotNull<IUgoBaseComponent>();
    private readonly IAcadNetFactory _nets = CwPlatform.ResolveNotNull<IAcadNetFactory>();
    private readonly IAcadTraceManager _traces = CwPlatform.ResolveNotNull<IAcadTraceManager>();

    internal HeatingIdObjects(HeatingIdSetup setup)
    {
        _setup = setup;
    }

    // Как место ИИ-инструментов продукта (SheetObjects.Make/Complete): перегрузки фабрики с точкой шлют событие создания до записи БД,
    // и обвязка радиатора открыла бы окно выбора изделия. Событие шлём сами после DbId: обвязка создаёт штуцера и байпас.
    internal Radiator Radiator(IAcadNet net, Point3d center, string title, bool bypass, bool maevski)
    {
        var typeId = _ugoTypes.GetTypeId(typeof(Radiator));
        var candidates = _ugoBase.UgoList.Where(x => x.UgoElemTypeId == typeId).ToArray();
        var ugo = candidates.FirstOrDefault(x => x.UgoCatalogPath?.IndexOf("Аксонометр", StringComparison.OrdinalIgnoreCase) is null or < 0);
        var id = _factory.CreateObject(net, ugo.IsNull() ? candidates.First() : ugo, wrapper => wrapper.WoElement.Center = center, false);
        var radiator = (Radiator)net.OpenObject(id);
        radiator.DbId = _setup.RadiatorDbId;
        radiator.SectionCount = 8;
        radiator.TitleName = title;
        radiator.Save();
        CwPlatform.ResolveNotNull<IObjectCreatorNotifier>().InvokeObjectsCreated(new List<IAcadObject> { radiator }, ObjectCreationMode.TechnicalEquipAssigned);

        var filling = radiator.RadiatorFilling;
        filling.IsPresentFirstLeftChoke = filling.IsPresentSecondLeftChoke = false;
        filling.IsPresentFirstTopChoke = filling.IsPresentSecondTopChoke = false;
        filling.IsPresentFirstBottomChoke = filling.IsPresentSecondBottomChoke = false;
        filling.IsPresentFirstRightChoke = filling.IsPresentSecondRightChoke = true;
        filling.IsPresentBypass = bypass;
        filling.FirstChokeId = ChokeIds.FirstRight;
        filling.SecondChokeId = ChokeIds.SecondRight;
        radiator.RadiatorFilling = filling;
        radiator.PipeId = _setup.PipeDbId;
        if (bypass)
        {
            radiator.Bypass.TapFixtureDb = (DbTap)net.DatabaseObjects.GetDataObject(typeof(DbTap), _setup.ThreeWayTapDbId)!.Object;
            radiator.Bypass.TapPosition = ChokeOnBypass.First;
        }
        if (maevski)
        {
            radiator.MaevskiTapId = _setup.MaevskiTapDbId;
        }
        radiator.Save();
        radiator.UpdateView();
        return radiator;
    }

    /// <summary>Труба от правых штуцеров радиатора вправо на length со свободным концом: нить на подающую и обратную систему.</summary>
    internal TbTrace PipeStub(Radiator radiator, double length)
    {
        var net = _nets.NewNet();
        var node = (Radiator)net.OpenObject(radiator.AcId);
        node.GetConnectionPoint(ChokeType.Right, out var start, out var cp);
        // Второй конец свободен (индекс -1), как у отвода в демо ВК.
        var link = _traces.LinkObjects<TbTrace>(net, node.AcId, node.AcId, start, start + new Point3d(length, 0, 0), cp, -1,
                       null!, string.Empty, new List<Point3d>())
                   ?? throw new InvalidOperationException($"Труба от «{radiator.TitleName}» не создана.");
        var pipe = (TbTrace)_nets.NewNet().OpenObject(link.AcId);
        pipe.FirstPointHeight = PipeHeight;
        pipe.LastPointHeight = PipeHeight;
        var configurations = CwPlatform.ResolveNotNull<IWaterSystemConfigurationService>();
        pipe.CopyThreads(_setup.Systems.Select(x => (IConfiguratedTraceThreadsProperties)new ConfiguratedTraceThreadsProperties(configurations)
        {
            ConfigurationId = x.Configuration.Id
        }).ToArray());
        foreach (var (thread, system) in pipe.Threads.Zip(_setup.Systems))
        {
            // Публичный путь к internal TbTrace.SetThreadIds (у новой нити ThreadId пуст) — как в демо ВК.
            thread.SystemPrp = system.Name;
            thread.SaveMe();
        }
        pipe.UpdateView();
        pipe.SaveMe();
        // Штуцера берут систему у нитей трубы (Radiator.UpdateConnection), по ней строятся удлинители.
        pipe.UpdateConnectedItems();
        ((Radiator)_nets.NewNet().OpenObject(radiator.AcId)).UpdateView();
        return pipe;
    }
}
