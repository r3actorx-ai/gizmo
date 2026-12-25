using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gizmo.Core.Library;

public enum LoadResult { New, Ok, RestoredFromBackup, Unreadable }

/// <summary>Saves one JSON file safely: a crash or power cut leaves either the old or the new version, plus a backup.</summary>
public sealed class JsonStore<T>(string path) where T : class, new()
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };
    private readonly object _gate = new();
    private string Backup => path + ".bak";

    public (T Value, LoadResult Result) Load()
    {
        lock (_gate)
        {
            bool existed = File.Exists(path) || File.Exists(Backup);
            if (TryRead(path) is { } main) return (main, LoadResult.Ok);
            if (TryRead(Backup) is { } backup)
            {
                KeepDamaged(path);
                File.Copy(Backup, path, true);
                return (backup, LoadResult.RestoredFromBackup);
            }
            if (!existed) return (new T(), LoadResult.New);
            KeepDamaged(path);
            return (new T(), LoadResult.Unreadable);
        }
    }

    public void Save(T value)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            using (var s = new FileStream(temp, FileMode.Create, FileAccess.Write))
            {
                JsonSerializer.Serialize(s, value, Options);
                s.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temp, path, Backup, true);
            else File.Move(temp, path);
        }
    }

    private static T? TryRead(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Options) : null; }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException) { return null; }
    }

    private static void KeepDamaged(string file)
    {
        if (File.Exists(file)) File.Copy(file, file + ".damaged", true);
    }
}
