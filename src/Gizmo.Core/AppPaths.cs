namespace Gizmo.Core;

/// <summary>Where Gizmo keeps things. GIZMO_DATA puts everything in one folder for testing.</summary>
public static class AppPaths
{
    private static readonly string? Override = Environment.GetEnvironmentVariable("GIZMO_DATA");
    private static string Under(Environment.SpecialFolder folder, string name) =>
        string.IsNullOrEmpty(Override) ? Path.Combine(Environment.GetFolderPath(folder), "Gizmo", name) : Path.Combine(Override, name);

    public static string Data { get; } = Create(string.IsNullOrEmpty(Override)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Gizmo") : Override);
    public static string Tools { get; } = Create(Under(Environment.SpecialFolder.LocalApplicationData, "tools"));
    public static string Temp { get; } = Create(Under(Environment.SpecialFolder.LocalApplicationData, "temp"));
    public static string DefaultMusic { get; } = string.IsNullOrEmpty(Override)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Gizmo") : Path.Combine(Override, "Music");

    private static string Create(string path) { Directory.CreateDirectory(path); return path; }
}
