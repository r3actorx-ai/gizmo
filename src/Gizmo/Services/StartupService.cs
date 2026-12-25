using Microsoft.Win32;

namespace Gizmo.Services;

/// <summary>"Start with Windows", for this user only.</summary>
public static class StartupService
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool Enabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(Key);
            return k?.GetValue("Gizmo") is string s && s.Contains(Environment.ProcessPath!, StringComparison.OrdinalIgnoreCase);
        }
        set
        {
            using var k = Registry.CurrentUser.CreateSubKey(Key);
            if (value) k.SetValue("Gizmo", $"\"{Environment.ProcessPath}\" --tray");
            else k.DeleteValue("Gizmo", false);
        }
    }
}
