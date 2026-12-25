using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Gizmo.Controls;
using Gizmo.Core.Downloads;

namespace Gizmo.Views;

/// <summary>Shown by the setup while the link downloader arrives.</summary>
public sealed class FetchToolsWindow : Window
{
    private readonly ProgressBar _bar = new() { Margin = new Thickness(0, 18, 0, 10) };
    private readonly TextBlock _note = Ui.Text("Connecting…", "Small");
    private readonly Button _button = new() { Content = "Skip for now", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
    private readonly CancellationTokenSource _cancel = new();

    public bool Succeeded { get; private set; }

    public FetchToolsWindow()
    {
        Title = "Gizmo Setup";
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/gizmo.ico"));
        Width = 470;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        SetResourceReference(BackgroundProperty, "Surface");
        FontFamily = (FontFamily)Application.Current.FindResource("Body");
        var p = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
        p.Children.Add(Ui.Text("Getting the link downloader", "H1"));
        var t = Ui.Text("Gizmo uses it to save songs from links. It comes straight from its makers.", "P");
        t.Margin = new Thickness(0, 6, 0, 0);
        p.Children.Add(t);
        p.Children.Add(_bar);
        p.Children.Add(_note);
        p.Children.Add(_button);
        Content = p;
        _button.Click += (_, _) => Close();
        Closing += (_, _) => _cancel.Cancel();
        Loaded += async (_, _) => await RunAsync();
    }

    private async Task RunAsync()
    {
        try
        {
            await new ToolManager().EnsureAsync(true, new Progress<ToolProgress>(x =>
            {
                _bar.Value = (x.Step - 1 + x.Fraction) / x.Steps;
                _note.Text = $"{x.Name}, {x.Fraction * 100:0}%";
            }), _cancel.Token);
            Succeeded = true;
            Close();
        }
        catch (OperationCanceledException) { }
        catch (ToolException ex)
        {
            _note.Text = ex.Message + " You can finish the setup; Gizmo tries again when you add your first link.";
            _button.Content = "Continue";
        }
    }
}
