using System;
using System.Collections.Generic;
using System.Linq;
using Nanosoft.Acad;
using Nanosoft.Acad.Events;
using Nanosoft.Heating.DB.DbObjects;
using Nanosoft.Heating.Nets.Radiators;
using Nanosoft.PipingDB.Valves;
using Nanosoft.Utils.Point3d;

namespace MyPlugin.Heating.Psa12986;

/// <summary>
/// Радиатор с обвязкой справа (два правых штуцера) и байпасом с трёхходовым краном.
/// </summary>
internal sealed class HeatingIdObjects
{
    private readonly HeatingIdSetup _setup;
    private readonly IWoObjectFactory _factory = CwPlatform.ResolveNotNull<IWoObjectFactory>();
    private readonly IUgoTypes _ugoTypes = CwPlatform.ResolveNotNull<IUgoTypes>();
    private readonly IUgoBaseComponent _ugoBase = CwPlatform.ResolveNotNull<IUgoBaseComponent>();

    internal HeatingIdObjects(HeatingIdSetup setup)
    {
        _setup = setup;
    }

    // Как место ИИ-инструментов продукта (SheetObjects.Make/Complete): перегрузки фабрики с точкой шлют событие создания до записи БД,
    // и обвязка радиатора открыла бы окно выбора изделия. Событие шлём сами после DbId: обвязка создаёт штуцера и байпас.
    internal Radiator RadiatorWithBypass(IAcadNet net, Point3d center, string title)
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
        filling.IsPresentBypass = true;
        filling.FirstChokeId = ChokeIds.FirstRight;
        filling.SecondChokeId = ChokeIds.SecondRight;
        radiator.RadiatorFilling = filling;
        radiator.PipeId = _setup.PipeDbId;
        radiator.Bypass.TapFixtureDb = (DbTap)net.DatabaseObjects.GetDataObject(typeof(DbTap), _setup.ThreeWayTapDbId)!.Object;
        radiator.Bypass.TapPosition = ChokeOnBypass.First;
        radiator.Save();
        radiator.UpdateView();
        return radiator;
    }
}
