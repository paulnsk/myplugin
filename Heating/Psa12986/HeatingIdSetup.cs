using System;
using System.Linq;
using MyPlugin.HierarchyTestCommands;
using Nanosoft.CAE.Db.DatabaseProxyComponent;
using Nanosoft.Heating.DbObjects;
using Nanosoft.Piping.Common.Ifaces;
using Nanosoft.Piping.Common.WaterSystems;
using Nanosoft.PipingDB.Valves;
using Nanosoft.WS.DbObjects;

namespace MyPlugin.Heating.Psa12986;

/// <summary>
/// Изделия и системы для сцен: труба, радиатор, трёхходовой кран байпаса, кран Маевского — из БД проекта или
/// импортом из подключённой БД; конфигурации трубы подающей и обратной систем (их Отопление создаёт без трубы).
/// </summary>
internal sealed class HeatingIdSetup
{
    private HeatingIdSetup(int pipeDbId, int radiatorDbId, int threeWayTapDbId, int maevskiTapDbId,
        (string Name, IWaterTubeConfiguration Configuration)[] systems)
    {
        PipeDbId = pipeDbId;
        RadiatorDbId = radiatorDbId;
        ThreeWayTapDbId = threeWayTapDbId;
        MaevskiTapDbId = maevskiTapDbId;
        Systems = systems;
    }

    internal int PipeDbId { get; }
    internal int RadiatorDbId { get; }
    internal int ThreeWayTapDbId { get; }
    internal int MaevskiTapDbId { get; }

    /// <summary>Подающая, затем обратная система с конфигурацией трубы — по нити на каждую.</summary>
    internal (string Name, IWaterTubeConfiguration Configuration)[] Systems { get; }

    internal string Summary => $"системы {string.Join(", ", Systems.Select(x => x.Name))}; изделия БД: труба {PipeDbId}, радиатор {RadiatorDbId}, " +
                               $"трёхходовой кран {ThreeWayTapDbId}, кран Маевского {MaevskiTapDbId}";

    internal static HeatingIdSetup Create()
    {
        var pipe = Product(typeof(DbPipe), x => x is DbPipe { Diameter: > 0 }, "трубы (DbPipe)");
        var systems = CwPlatform.ResolveNotNull<IWaterSystemService>();
        var configurations = CwPlatform.ResolveNotNull<IWaterSystemConfigurationService>();
        var pair = new[] { systems.GetFeadSystems().First(), systems.GetReturnSystems().First() }
            .Select(x => (x.Name, configurations.GetConfigurationByProps(x.Id, pipe, 0, 0))).ToArray();
        configurations.Save();
        return new HeatingIdSetup(pipe,
            // Записей типа Radiator в поставляемых БД нет (только секции и конвекторы): берём секционный, как обычный радиатор.
            Product(typeof(DbRadiator), x => x is DbRadiator { RadiatorType: RadiatorType.Section }, "секционного радиатора (DbRadiator)"),
            Product(typeof(DbTap), x => x is DbTap { TapType: TapType.ThreeWay }, "трёхходового крана (DbTap)"),
            Product(typeof(DbTap), x => x is DbTap { TapPurpose: TapPurpose.AirDrain }, "крана для спуска воздуха (DbTap)"),
            pair);
    }

    private static int Product(Type dbType, Func<object, bool> filter, string what) =>
        ProjectDatabaseProducts.GetOrImport(CwPlatform.ResolveNotNull<IDatabaseProxyComponent>(), dbType, 1, filter).FirstOrDefault() is var id and > 0
            ? id
            : throw new InvalidOperationException($"Нет {what} ни в БД проекта, ни в подключённых БД.");
}
