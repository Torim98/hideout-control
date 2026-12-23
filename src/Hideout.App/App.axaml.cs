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
