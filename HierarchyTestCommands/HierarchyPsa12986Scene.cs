namespace MyPlugin.HierarchyTestCommands;

/// <summary>
/// PSA-12986, Электрика: канал по трассе с одним изломом. Объект модели строится на каждый прямой отрезок,
/// и все отрезки одной трубы (короба) получают один SubId — номер трубы в сечении (ScsTubeCanal, ScsCabelCanal).
/// </summary>
internal static class HierarchyPsa12986Scene
{
    private const string Plan = "План 1";
    private const double Height = 2500;

    internal static HierarchyTestScene Create()
    {
        var scene = new HierarchyTestScene();
        var zone = HierarchyRotationScene.Rectangle("КАНАЛЫ", "Zone", Plan, 0, 0, 24000, 14000);
        zone.LogicalId = "PSA-12986";
        zone.Name = "Каналы с изломом";
        zone.DrawOutline = false;
        zone.Description = new[]
        {
            "PSA-12986: канал по трассе с одним изломом",
            "оба прямых отрезка получают один SubId — id совпадают"
        };
        scene.Contours.Add(zone);
        scene.Canals.Add(new HierarchyTestCanal
        {
            ContourKey = zone.Key, Name = "Труба: два отрезка, один SubId", Height = Height,
            Points = new[] { new[] { 2000d, 3000 }, new[] { 10000d, 3000 }, new[] { 10000d, 11000 } }
        });
        scene.Canals.Add(new HierarchyTestCanal
        {
            ContourKey = zone.Key, Name = "Короб: два отрезка, один SubId", Height = Height, Box = true,
            Points = new[] { new[] { 13000d, 3000 }, new[] { 21000d, 3000 }, new[] { 21000d, 11000 } }
        });
        return scene;
    }
}
