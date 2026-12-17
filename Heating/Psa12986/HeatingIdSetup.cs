using System;
using System.Linq;
using MyPlugin.HierarchyTestCommands;
using Nanosoft.CAE.Db.DatabaseProxyComponent;
using Nanosoft.Heating.DbObjects;
using Nanosoft.PipingDB.Valves;
using Nanosoft.WS.DbObjects;

namespace MyPlugin.Heating.Psa12986;

/// <summary>
/// Изделия для сцены байпаса: труба обвязки, радиатор и трёхходовой кран — из БД проекта или импортом из подключённой БД
/// (шаблон БД нового проекта Отопления пуст).
/// </summary>
internal sealed class HeatingIdSetup
{
    private HeatingIdSetup(int pipeDbId, int radiatorDbId, int threeWayTapDbId)
    {
        PipeDbId = pipeDbId;
        RadiatorDbId = radiatorDbId;
        ThreeWayTapDbId = threeWayTapDbId;
    }

    internal int PipeDbId { get; }
    internal int RadiatorDbId { get; }
    internal int ThreeWayTapDbId { get; }

    internal string Summary => $"изделия БД: труба {PipeDbId}, радиатор {RadiatorDbId}, трёхходовой кран {ThreeWayTapDbId}";

    internal static HeatingIdSetup Create() => new(
        Product(typeof(DbPipe), x => x is DbPipe { Diameter: > 0 }, "трубы (DbPipe)"),
        // Записей типа Radiator в поставляемых БД нет (только секции и конвекторы): берём секционный, как обычный радиатор.
        Product(typeof(DbRadiator), x => x is DbRadiator { RadiatorType: RadiatorType.Section }, "секционного радиатора (DbRadiator)"),
        Product(typeof(DbTap), x => x is DbTap { TapType: TapType.ThreeWay }, "трёхходового крана (DbTap)"));

    private static int Product(Type dbType, Func<object, bool> filter, string what) =>
        ProjectDatabaseProducts.GetOrImport(CwPlatform.ResolveNotNull<IDatabaseProxyComponent>(), dbType, 1, filter).FirstOrDefault() is var id and > 0
            ? id
            : throw new InvalidOperationException($"Нет {what} ни в БД проекта, ни в подключённых БД.");
}
