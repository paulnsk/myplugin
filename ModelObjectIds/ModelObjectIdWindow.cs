using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using Nanosoft.Acad;
using Nanosoft.Acad.Interop.NativeComponent;
using Nanosoft.Acad.Module;
using Nanosoft.Utils;

namespace MyPlugin.ModelObjectIds;

/// <summary>
/// Немодальное окно отчёта: вердикт крупно, что ждём в сцене, как читать; ниже части по владельцам — владельцы с проблемами
/// сверху и раскрыты, остальные свёрнуты. Двойной щелчок или кнопка — объект плана на экране; проблемные объекты плана
/// подсвечены красным, пока окно открыто.
/// </summary>
internal sealed class ModelObjectIdWindow : Window
{
    private readonly IAcadHighlightManager _highlight = CwPlatform.ResolveNotNull<IAcadHighlightManager>();
    private readonly GlobalId[] _problems;
    private readonly DataGrid _grid;

    private ModelObjectIdWindow(ModelObjectIdReport report, string title, string? expected, string? reportPath)
    {
        _problems = report.ProblemObjects.Select(x => x.AcId).ToArray();
        Title = "Id объектов модели в IFC — " + title;
        Width = 1250;
        Height = 640;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var ok = report.Exports.All(x => x.Error == null) && _problems.Length == 0;
        var top = new StackPanel();
        top.Children.Add(new TextBlock
        {
            Text = report.Verdict(), FontSize = 18, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8),
            Background = ok ? Brushes.Honeydew : Brushes.MistyRose, Foreground = ok ? Brushes.DarkGreen : Brushes.DarkRed
        });
        if (expected != null)
        {
            top.Children.Add(new TextBlock { Text = "Что должна показать сцена: " + expected, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 0), FontWeight = FontWeights.SemiBold });
        }
        top.Children.Add(new TextBlock { Text = Legend, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 4), Foreground = Brushes.DimGray });
        top.Children.Add(new TextBlock
        {
            Text = "Выгрузки (узлы иерархии): " + string.Join(", ", report.Exports.Select(x => x.Error == null ? x.Root : $"{x.Root} — {x.Error}")),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 8, 4)
        });

        var view = new ListCollectionView(report.Owners.SelectMany(x => x.Parts.Select(p => new Row(x, p))).ToList());
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Row.Group)));
        _grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, Margin = new Thickness(8, 0, 8, 0),
            ItemsSource = view
        };
        foreach (var (header, path) in new[]
                 {
                     ("Часть", nameof(Row.Part)), ("Объект плана", nameof(Row.PlanObject)), ("Выгрузка", nameof(Row.Export)),
                     ("SubId", nameof(Row.SubId)), ("Номер в id", nameof(Row.Number)), ("Id в IFC (GlobalId)", nameof(Row.Id)), ("Проблема", nameof(Row.Problem))
                 })
        {
            _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path) });
        }
        var problemRow = new DataTrigger { Binding = new Binding(nameof(Row.HasProblem)), Value = true };
        problemRow.Setters.Add(new Setter(BackgroundProperty, Brushes.MistyRose));
        var rowStyle = new Style(typeof(DataGridRow));
        rowStyle.Triggers.Add(problemRow);
        _grid.RowStyle = rowStyle;
        _grid.GroupStyle.Add(new GroupStyle { ContainerStyle = GroupContainer() });
        _grid.MouseDoubleClick += (_, _) => ShowSelected();

        var show = new Button { Content = "Показать на плане", Padding = new Thickness(12, 3, 12, 3), Margin = new Thickness(0, 0, 8, 0) };
        show.Click += (_, _) => ShowSelected();
        var close = new Button { Content = "Закрыть", Padding = new Thickness(12, 3, 12, 3), IsCancel = true };
        close.Click += (_, _) => Close();
        var buttons = new DockPanel { Margin = new Thickness(8) };
        var right = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        right.Children.Add(show);
        right.Children.Add(close);
        DockPanel.SetDock(right, Dock.Right);
        buttons.Children.Add(right);
        buttons.Children.Add(new TextBlock
        {
            Text = reportPath == null ? "" : "Отчёт для HTML (было/стало): " + reportPath, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var layout = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        layout.Children.Add(top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(_grid);
        Content = layout;
        Closed += (_, _) => _highlight.UnhighlightObjects();
    }

    internal const string Legend =
        "Как читать. Часть — объект модели, из неё выгрузка делает один элемент IFC. Владелец — объект чертежа, из AcId которого строится id части; " +
        "id = AcId владельца + номер части (SubId, если часть его задаёт, иначе счётчик частей владельца в выгрузке). " +
        "Красное — проблема: «случайный id» — номер повторился, и IFC подставил случайный (меняется при каждой выгрузке); " +
        "«пустой владелец» — у части нет владельца, номер общий на всю выгрузку; «нестабилен» — в другом узле та же часть получила другой id; " +
        "«дубль id» — два элемента с одним id. Владельцы без проблем свёрнуты. Двойной щелчок по строке — показать объект плана.";

    /// <summary>Подсветить проблемные объекты на плане и показать окно, не блокируя nanoCAD.</summary>
    internal static void Show(ModelObjectIdReport report, string title, string? expected, string? reportPath)
    {
        var window = new ModelObjectIdWindow(report, title, expected, reportPath);
        window.Highlight();
        new WindowInteropHelper(window).Owner = CwPlatform.ResolveNotNull<IEngProjectService>().GetCadWindowHandle();
        window.Show();
    }

    // Группа — раскрывающийся заголовок владельца; раскрыта, если у владельца есть проблема (Row.GroupHasProblem одинаков в группе).
    private static Style GroupContainer()
    {
        var expander = new FrameworkElementFactory(typeof(Expander));
        expander.SetBinding(HeaderedContentControl.HeaderProperty, new Binding("Items[0]." + nameof(Row.GroupHeader)));
        expander.SetBinding(Expander.IsExpandedProperty, new Binding("Items[0]." + nameof(Row.GroupHasProblem)) { Mode = BindingMode.OneTime });
        expander.SetValue(FontWeightProperty, FontWeights.SemiBold);
        var items = new FrameworkElementFactory(typeof(ItemsPresenter));
        items.SetValue(FontWeightProperty, FontWeights.Normal);
        expander.AppendChild(items);
        var style = new Style(typeof(GroupItem));
        style.Setters.Add(new Setter(TemplateProperty, new ControlTemplate(typeof(GroupItem)) { VisualTree = expander }));
        return style;
    }

    private void Highlight()
    {
        if (_problems.Length > 0)
        {
            _highlight.HighlightObjects(_problems, 255, 0, 0);
        }
    }

    // Показ снимает подсветку: возвращаем её проблемным объектам.
    private void ShowSelected()
    {
        if (_grid.SelectedItem is not Row row)
        {
            return;
        }
        CwPlatform.ResolveNotNull<ICadShowOnPlanService>().ShowObjects(new List<GlobalId> { row.AcId },
            new ShowObjectSettings { Select = true, WaitUserInput = false });
        Highlight();
    }

    internal sealed class Row
    {
        internal Row(IdOwner owner, IdPart part)
        {
            AcId = part.Plan.AcId;
            Group = owner.Owner;
            var plans = string.Join(", ", owner.Parts.Select(x => $"«{x.Plan.Title}»").Distinct());
            GroupHasProblem = owner.HasProblems;
            GroupHeader = $"{(owner.HasProblems ? "ПРОБЛЕМА" : "ок")} · владелец: {owner.Name}" +
                          (owner.OwnerType.Length == 0 ? "" : $" (handle {owner.Owner})") + $" · частей {owner.Parts.Count} · в {plans}";
            PlanObject = $"{part.Plan.Title} (handle {ModelObjectIdReport.Handle(part.Plan.AcId)})";
            Export = part.Export;
            Part = $"{part.Name}  [{part.Model}{(part.Properties == null ? "" : " / " + part.Properties)}]";
            SubId = part.SubId?.ToString() ?? "нет (счётчик)";
            Number = part.Number?.ToString() ?? "—";
            Id = part.Id.ToString();
            HasProblem = part.Problems.Count > 0;
            Problem = HasProblem ? string.Join(", ", part.Problems) : "нет";
        }

        internal GlobalId AcId { get; }
        public string Group { get; }
        public string GroupHeader { get; }
        public bool GroupHasProblem { get; }
        public string PlanObject { get; }
        public string Export { get; }
        public string Part { get; }
        public string SubId { get; }
        public string Number { get; }
        public string Id { get; }
        public bool HasProblem { get; }
        public string Problem { get; }
    }
}
