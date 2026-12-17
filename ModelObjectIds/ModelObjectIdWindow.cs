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
/// Немодальное окно отчёта: вердикт крупно, ниже части объектов (проблемные сверху и красным).
/// Двойной щелчок или кнопка — объект плана на экране; проблемные объекты на плане подсвечены красным, пока окно открыто.
/// </summary>
internal sealed class ModelObjectIdWindow : Window
{
    private readonly IAcadHighlightManager _highlight = CwPlatform.ResolveNotNull<IAcadHighlightManager>();
    private readonly GlobalId[] _problems;
    private readonly DataGrid _grid;

    private ModelObjectIdWindow(ModelObjectIdReport report, string title, string? reportPath)
    {
        _problems = report.ProblemObjects.Select(x => x.AcId).ToArray();
        Title = "Id объектов модели в IFC — " + title;
        Width = 1250;
        Height = 560;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        var ok = report.Exports.All(x => x.Error == null) && _problems.Length == 0;
        var verdict = new TextBlock
        {
            Text = report.Verdict(), FontSize = 16, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8),
            Background = ok ? Brushes.Honeydew : Brushes.MistyRose, Foreground = ok ? Brushes.DarkGreen : Brushes.DarkRed
        };
        var legend = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 4, 8, 4),
            Text = "Id части = AcId владельца + номер: SubId части, а без SubId — счётчик частей владельца в выгрузке. " +
                   $"«{ModelObjectIdReport.Random}» — номер повторился, IFC подставил Guid.NewGuid(): id меняется при каждой выгрузке. " +
                   $"«{ModelObjectIdReport.EmptyOwner}» — части не назначен владелец, номер общий на всю выгрузку. " +
                   $"«{ModelObjectIdReport.Unstable}» — в другой выгрузке (другом узле) та же часть получила другой id. " +
                   "Выгрузки: " + string.Join(", ", report.Exports.Select(x => x.Error == null ? x.Root : $"{x.Root} — {x.Error}")) +
                   ". Двойной щелчок по строке — показать объект на плане."
        };

        _grid = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = true, SelectionMode = DataGridSelectionMode.Single, Margin = new Thickness(8, 0, 8, 0),
            ItemsSource = report.Objects.SelectMany(x => x.Parts.Select(p => new Row(x, p))).ToArray()
        };
        foreach (var (header, path) in new[]
                 {
                     ("Объект плана", nameof(Row.PlanObject)), ("Выгрузка", nameof(Row.Export)), ("Часть: объект модели / свойства", nameof(Row.Part)),
                     ("SubId", nameof(Row.SubId)), ("Владелец id", nameof(Row.Owner)), ("Номер в id", nameof(Row.Number)),
                     ("Id в IFC (GlobalId)", nameof(Row.Id)), ("Проблема", nameof(Row.Problem))
                 })
        {
            _grid.Columns.Add(new DataGridTextColumn { Header = header, Binding = new Binding(path) });
        }
        var problemRow = new DataTrigger { Binding = new Binding(nameof(Row.HasProblem)), Value = true };
        problemRow.Setters.Add(new Setter(BackgroundProperty, Brushes.MistyRose));
        var rowStyle = new Style(typeof(DataGridRow));
        rowStyle.Triggers.Add(problemRow);
        _grid.RowStyle = rowStyle;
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
        foreach (var top in new FrameworkElement[] { verdict, legend })
        {
            DockPanel.SetDock(top, Dock.Top);
            layout.Children.Add(top);
        }
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(_grid);
        Content = layout;
        Closed += (_, _) => _highlight.UnhighlightObjects();
    }

    /// <summary>Подсветить проблемные объекты на плане и показать окно, не блокируя nanoCAD.</summary>
    internal static void Show(ModelObjectIdReport report, string title, string? reportPath)
    {
        var window = new ModelObjectIdWindow(report, title, reportPath);
        window.Highlight();
        new WindowInteropHelper(window).Owner = CwPlatform.ResolveNotNull<IEngProjectService>().GetCadWindowHandle();
        window.Show();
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
        internal Row(IdPlanObject plan, IdPart part)
        {
            AcId = plan.AcId;
            PlanObject = $"{plan.Title} ({plan.Type}, handle {ModelObjectIdReport.Handle(plan.AcId)})";
            Export = part.Export;
            Part = part.Properties == null ? part.Model : $"{part.Model} / {part.Properties}";
            SubId = part.SubId?.ToString() ?? "нет (счётчик)";
            Owner = part.Owner == ModelObjectIdReport.Handle(plan.AcId) ? "сам объект" : $"{part.OwnerType} {part.Owner}".Trim();
            Number = part.Number?.ToString() ?? "—";
            Id = part.Id.ToString();
            HasProblem = part.Problems.Count > 0;
            Problem = HasProblem ? string.Join(", ", part.Problems) : "нет";
        }

        internal GlobalId AcId { get; }
        public string PlanObject { get; }
        public string Export { get; }
        public string Part { get; }
        public string SubId { get; }
        public string Owner { get; }
        public string Number { get; }
        public string Id { get; }
        public bool HasProblem { get; }
        public string Problem { get; }
    }
}
