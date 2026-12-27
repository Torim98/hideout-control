using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Data.Converters;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Hideout.App.ViewModels;
using Hideout.App.Views;
using Hideout.Core;

namespace Hideout.App;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
            var shell = new ShellViewModel(window, AppSettings.Load());
            window.DataContext = shell;
            desktop.MainWindow = window;
            SelfUpdate.CleanUp();
            _ = shell.CheckForUpdate();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

/// <summary>Überschrift in Großbuchstaben. Der Text selbst bleibt unverändert, Avalonia kennt kein text-transform.</summary>
public sealed class Caps : TextBlock
{
    protected override Type StyleKeyOverride => typeof(TextBlock);
    protected override TextLayout CreateTextLayout(string? text) => base.CreateTextLayout(text?.Replace("ß", "ss").ToUpper(CultureInfo.CurrentCulture));
}

/// <summary>Baut nur das Bedienelement, das ein Wert braucht. Hunderte unsichtbare Regler machen lange Listen sonst träge.</summary>
public sealed class SettingEditor : Avalonia.Controls.Templates.IDataTemplate
{
    public Avalonia.Controls.Templates.IDataTemplate? Flag { get; set; }
    public Avalonia.Controls.Templates.IDataTemplate? Choice { get; set; }
    public Avalonia.Controls.Templates.IDataTemplate? Input { get; set; }
    public bool Match(object? data) => data is ViewModels.SettingRow;
    public Control? Build(object? data) => (data is ViewModels.SettingRow row ? row.IsFlag ? Flag : row.IsChoice ? Choice : Input : null)?.Build(data);
}

/// <summary>Setzt kurze Karten nebeneinander, solange der Platz reicht, und alle anderen über die ganze Breite.</summary>
public sealed class CardPanel : Panel
{
    private const double Gap = 12, MinWidth_ = 300;
    protected override Size MeasureOverride(Size available) => Place(available.Width, (child, area) => child.Measure(area.Size.WithHeight(double.PositiveInfinity)));
    protected override Size ArrangeOverride(Size final) => Place(final.Width, (child, area) => child.Arrange(area));

    private Size Place(double width, Action<Control, Rect> place)
    {
        if (double.IsInfinity(width)) width = 640;
        var columns = Math.Max(1, (int)((width + Gap) / (MinWidth_ + Gap)));
        var narrow = (width - Gap * (columns - 1)) / columns;
        double top = 0, height = 0;
        var column = 0;
        foreach (var child in Children)
        {
            var compact = child.DataContext is ViewModels.SettingGroup { Compact: true };
            if (column > 0 && (!compact || column == columns)) { top += height + Gap; (height, column) = (0, 0); }
            place(child, new Rect(column * (narrow + Gap), top, compact ? narrow : width, child.DesiredSize.Height));
            height = Math.Max(height, child.DesiredSize.Height);
            if (compact) column++;
            else { top += height + Gap; height = 0; }
        }
        return new Size(width, column > 0 ? top + height : Math.Max(0, top - Gap));
    }
}

public sealed class GeometryConverter : IValueConverter
{
    public object? Convert(object? value, Type type, object? parameter, CultureInfo culture) => value is string path ? Geometry.Parse(path) : null;
    public object ConvertBack(object? value, Type type, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class BrushConverter : IValueConverter
{
    public object? Convert(object? value, Type type, object? parameter, CultureInfo culture) => value is string color ? Brush.Parse(color) : null;
    public object ConvertBack(object? value, Type type, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class LogBrushConverter : IValueConverter
{
    public object Convert(object? value, Type type, object? parameter, CultureInfo culture) => Brush.Parse(value switch
    {
        LogLevel.Error => "#E07A63", LogLevel.Warning => "#D0A24C", LogLevel.Success => "#9DBB6B", _ => "#B4B1A2",
    });
    public object ConvertBack(object? value, Type type, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
