using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Gizmo.Core.Input;
using Gizmo.Services;

namespace Gizmo.Controls;

/// <summary>Click it, press keys, done.</summary>
public sealed class ShortcutBox : StackPanel
{
    private readonly AppHost _host;
    private readonly Func<string, string?> _problem;
    private readonly Button _record = new() { MinWidth = 170, HorizontalContentAlignment = HorizontalAlignment.Left };
    private readonly Button _clear = new() { Content = "\uE711", ToolTip = "Remove shortcut" };
    private readonly TextBlock _note = Ui.Text("", "Small");
    private bool _recording;

    public ShortcutBox(AppHost host, string? value, Func<string, string?> problem, Action<string?> changed, string name)
    {
        _host = host;
        _problem = problem;
        Value = value;
        Changed = changed;
        _clear.SetResourceReference(StyleProperty, "Icon");
        AutomationProperties.SetName(_record, name);
        AutomationProperties.SetName(_clear, "Remove shortcut");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_record);
        row.Children.Add(_clear);
        Children.Add(row);
        _note.Margin = new Thickness(0, 5, 0, 0);
        Children.Add(_note);
        _record.Click += (_, _) => { if (!_recording) Start(); };
        _record.PreviewKeyDown += OnKey;
        _record.LostKeyboardFocus += (_, _) => Stop();
        _clear.Click += (_, _) => { Value = null; Changed(null); Note(null); Show(); };
        Unloaded += (_, _) => Stop();
        Note(null);
        Show();
    }

    public string? Value { get; private set; }
    private Action<string?> Changed { get; }

    private void Show()
    {
        _record.Content = _recording ? "Press the keys…" : Value ?? "Set shortcut";
        _clear.Visibility = Value != null && !_recording ? Visibility.Visible : Visibility.Hidden;
    }

    private void Note(string? text) { _note.Text = text ?? ""; _note.Visibility = text == null ? Visibility.Collapsed : Visibility.Visible; }

    private void Start() { _recording = true; _host.Hotkeys.Suspend(); Lock(true); Note(null); Show(); }

    private void Stop()
    {
        if (!_recording) return;
        _recording = false;
        _host.Hotkeys.Resume();
        Lock(false);
        Show();
    }

    private void Lock(bool on)
    {
        DependencyObject? d = this;
        while (d != null && d is not Dialog) d = System.Windows.Media.VisualTreeHelper.GetParent(d);
        if (d is Dialog dialog) dialog.Locked = on;
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!_recording) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key == Key.ImeProcessed ? e.ImeProcessedKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin or Key.None) return;
        if (key == Key.Escape) { Stop(); return; }
        var held = Keyboard.Modifiers;
        var mods = (held.HasFlag(ModifierKeys.Control) ? HotkeyModifiers.Ctrl : 0) | (held.HasFlag(ModifierKeys.Alt) ? HotkeyModifiers.Alt : 0)
            | (held.HasFlag(ModifierKeys.Shift) ? HotkeyModifiers.Shift : 0) | (held.HasFlag(ModifierKeys.Windows) ? HotkeyModifiers.Win : 0);
        var text = new HotkeyGesture(mods, (uint)KeyInterop.VirtualKeyFromKey(key)).ToString();
        if (_problem(text) is { } problem) { Note(problem); return; } // keep listening for a better one
        Value = text;
        Changed(text);
        Note(null);
        Stop();
    }
}
