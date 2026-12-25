using System.Text.Json.Serialization;

namespace Gizmo.Core.Library;

public enum ItemKind { Sound, Music, Spotify, YouTube }
public enum PressAgain { Stop, Restart }

public sealed class LibraryItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ItemKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string? Artist { get; set; }
    public string? File { get; set; }
    public string? SpotifyUri { get; set; }
    public string? YouTubeId { get; set; }
    public string? SourceUrl { get; set; }
    public string? ImageUrl { get; set; }
    public double DurationSeconds { get; set; }
    public float Volume { get; set; } = 1;
    public string? Hotkey { get; set; }
    public PressAgain PressAgain { get; set; }
    public DateTime Added { get; set; } = DateTime.UtcNow;

    /// <summary>Plays straight from Spotify or YouTube, without a file.</summary>
    [JsonIgnore] public bool IsLive => Kind is ItemKind.Spotify or ItemKind.YouTube;
    [JsonIgnore] public string? LiveUri => Kind switch { ItemKind.Spotify => SpotifyUri, ItemKind.YouTube => "youtube:video:" + YouTubeId, _ => null };
    [JsonIgnore] public bool FileMissing => !IsLive && !System.IO.File.Exists(File);
}

public sealed class Playlist
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New playlist";
    public string Icon { get; set; } = "♪";
    public string Color { get; set; } = "#8B7CFF";
    public List<string> ItemIds { get; set; } = new();
    public string? Hotkey { get; set; }
    public bool Shuffle { get; set; }
    /// <summary>Set for a Spotify playlist or album, which plays live as a whole.</summary>
    public string? SpotifyUri { get; set; }
    public string? SourceUrl { get; set; }
    public string? ImageUrl { get; set; }
}

public sealed class TabEntry
{
    public string Id { get; set; } = "";
    public bool IsPlaylist { get; set; }
}

public sealed class CustomTab
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New tab";
    public string Icon { get; set; } = "★";
    public string Color { get; set; } = "#8B7CFF";
    public List<TabEntry> Entries { get; set; } = new();
}

public sealed class LibraryData
{
    public int Version { get; set; } = 1;
    public List<LibraryItem> Items { get; set; } = new();
    public List<Playlist> Playlists { get; set; } = new();
    public List<CustomTab> Tabs { get; set; } = new();
}

public sealed class AppSettings
{
    public bool SetupDone { get; set; }
    /// <summary>The version the person chose to skip. It is offered by the button only, not by a message.</summary>
    public string? SkippedUpdate { get; set; }
    /// <summary>The one mic people hear you through.</summary>
    public string? MicDevice { get; set; }
    /// <summary>Only used when Gizmo has to carry the voice into that mic.</summary>
    public string VoiceDevice { get; set; } = "";
    public bool VoiceEnabled { get; set; } = true;
    /// <summary>Where Gizmo plays so that its sounds come out of <see cref="MicDevice"/>.</summary>
    public string? VirtualMicDevice { get; set; }
    public string MonitorDevice { get; set; } = "";
    public float VoiceVolume { get; set; } = 1;
    public float MusicVolume { get; set; } = 0.6f;
    public float MonitorVolume { get; set; } = 0.6f;
    public bool VoiceMuted { get; set; }
    public bool MusicMuted { get; set; }
    public bool MonitorMuted { get; set; }
    public bool NoiseCancellation { get; set; }
    public bool HearMyself { get; set; }
    public bool AutoLower { get; set; }
    public float AutoLowerAmount { get; set; } = 0.6f;

    public string Theme { get; set; } = "Lagoon";
    public string CustomBackground { get; set; } = "#16181D";
    public string CustomAccent { get; set; } = "#FF7A3D";

    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool CloseToTray { get; set; } = true;
    public string? DownloadFolder { get; set; }

    public string? StopAllHotkey { get; set; }
    public string? NextHotkey { get; set; }
    public string? PlayPauseHotkey { get; set; }
    public string? MuteMicHotkey { get; set; }
    public string? VolumeUpHotkey { get; set; }
    public string? VolumeDownHotkey { get; set; }

    public string? SpotifyClientId { get; set; }
    public bool SpotifyToMic { get; set; } = true;
    public bool Shuffle { get; set; }
    public string Repeat { get; set; } = "Off";
    public double WindowWidth { get; set; }
    public double WindowHeight { get; set; }

    [JsonIgnore] public string MusicFolder => string.IsNullOrWhiteSpace(DownloadFolder) ? AppPaths.DefaultMusic : DownloadFolder;
}
