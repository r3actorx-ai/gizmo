using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Gizmo.Controls;

/// <summary>A question or a small form, shown on top of the window.</summary>
public sealed class Dialog : Border
{
    private readonly TaskCompletionSource<string?> _answer = new();
    private readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 24, 0, 0) };

    public Dialog(string title, string? text = null, double width = 440)
    {
        Width = width;
        CornerRadius = new CornerRadius(16);
        Padding = new Thickness(22, 18, 22, 18);
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(BorderBrushProperty, "Line");
        BorderThickness = new Thickness(1);
        AutomationProperties.SetName(this, title);
        KeyboardNavigation.SetTabNavigation(this, KeyboardNavigationMode.Cycle);
        var all = new StackPanel { Margin = new Thickness(6) }; // room for the focus outline
        all.Children.Add(Ui.Text(title, "H2"));
        if (text != null) { var t = Ui.Text(text, "P"); t.Margin = new Thickness(0, 8, 0, 0); all.Children.Add(t); }
        all.Children.Add(Body);
        all.Children.Add(_buttons);
        Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = all, Focusable = false };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !Locked) { e.Handled = true; Close(null); } };
    }

    /// <summary>Set while a shortcut is being recorded, so Esc cancels that instead of the dialog.</summary>
    public bool Locked { get; set; }
    public StackPanel Body { get; } = new() { Margin = new Thickness(0, 14, 0, 0) };
    public Task<string?> Answer => _answer.Task;
    public void Close(string? answer) => _answer.TrySetResult(answer);

    /// <summary>Adds a button. The dialog closes with <paramref name="answer"/> unless <paramref name="check"/> says no.</summary>
    public Dialog Button(string text, string? answer, bool primary = false, Func<bool>? check = null)
    {
        var b = new Button { Content = text, IsDefault = primary, Margin = new Thickness(8, 0, 0, 0) };
        b.SetResourceReference(StyleProperty, primary ? "Primary" : "Quiet");
        b.Click += (_, _) => { if (check?.Invoke() ?? true) Close(answer); };
        _buttons.Children.Add(b);
        return this;
    }

    public void Field(string label, FrameworkElement input)
    {
        var l = Ui.Text(label, "Small");
        l.Margin = new Thickness(0, Body.Children.Count == 0 ? 0 : 14, 0, 6);
        Body.Children.Add(l);
        AutomationProperties.SetName(input, label);
        Body.Children.Add(input);
    }
}

public static class Ui
{
    public static TextBlock Text(string text, string style)
    {
        var t = new TextBlock { Text = text };
        t.SetResourceReference(FrameworkElement.StyleProperty, style);
        return t;
    }

    public static MenuItem Item(string header, Action run, bool check = false)
    {
        var m = new MenuItem { Header = new TextBlock { Text = header, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 260 }, IsChecked = check };
        AutomationProperties.SetName(m, header);
        m.Click += (_, _) => run();
        return m;
    }

    public static string Time(double seconds)
    {
        if (seconds <= 0 || double.IsNaN(seconds)) return "";
        var t = TimeSpan.FromSeconds(seconds < 1 ? 1 : Math.Floor(seconds));
        return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}
