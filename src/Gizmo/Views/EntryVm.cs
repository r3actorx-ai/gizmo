using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Gizmo.Controls;
using Gizmo.Core.Library;
using Gizmo.Services;
using Gizmo.Themes;

namespace Gizmo.Views;

/// <summary>One pad or row: a sound, a song or a playlist.</summary>
public sealed class EntryVm : INotifyPropertyChanged
{
    private bool _playing, _paused;

    public EntryVm(LibraryItem item)
    {
        Item = item;
        Title = item.Title;
        Missing = item.FileMissing;
        Subtitle = Missing ? "File not found" : item.Artist ?? (item.Kind == ItemKind.Sound ? "" : item.Kind == ItemKind.Spotify ? "Spotify" : item.Kind == ItemKind.YouTube ? "YouTube" : "");
        Hotkey = item.Hotkey ?? "";
        Time = Ui.Time(item.DurationSeconds);
        Image = item.ImageUrl;
        Glyph = item.Kind switch { ItemKind.Sound => "\uE767", ItemKind.Spotify => "\uE701", ItemKind.YouTube => "\uE714", _ => "\uE8D6" };
    }

    public EntryVm(Playlist playlist, SoundLibrary library)
    {
        Playlist = playlist;
        Title = playlist.Name;
        int n = playlist.ItemIds.Count;
        Subtitle = playlist.SpotifyUri != null ? "Plays live from Spotify" : n == 1 ? "1 song" : $"{n} songs";
        Hotkey = playlist.Hotkey ?? "";
        Time = playlist.SpotifyUri != null ? "" : Ui.Time(library.ItemsOf(playlist).Sum(i => i.DurationSeconds));
        Image = playlist.ImageUrl ?? library.ItemsOf(playlist).FirstOrDefault(i => i.ImageUrl != null)?.ImageUrl;
        Glyph = playlist.Icon.Length > 0 ? playlist.Icon : "♪";
        var c = Theme.Parse(playlist.Color, "#8B7CFF");
        Tint = new SolidColorBrush(c);
        TintInk = new SolidColorBrush(Theme.InkOn(c));
        Tint.Freeze(); TintInk.Freeze();
    }

    public LibraryItem? Item { get; }
    public Playlist? Playlist { get; }
    public bool IsPlaylist => Playlist != null;
    public string Id => Item?.Id ?? Playlist!.Id;
    public string Title { get; }
    public string Subtitle { get; }
    public string Hotkey { get; }
    public string Time { get; }
    public string? Image { get; }
    public string Glyph { get; }
    public bool Missing { get; }
    public Brush? Tint { get; }
    public Brush? TintInk { get; }
    public string Spoken => $"{Title}{(Subtitle == "" ? "" : ", " + Subtitle)}{(Hotkey == "" ? "" : ", shortcut " + Hotkey)}{(Playing ? ", playing" : "")}";

    public bool Playing { get => _playing; private set => Set(ref _playing, value); }
    public bool Paused { get => _paused; private set => Set(ref _paused, value); }

    public void Update(AppHost host)
    {
        var now = host.Playback.Now;
        bool current = IsPlaylist ? now?.PlaylistId == Id : now?.ItemId == Id;
        Playing = (Item != null && host.Playback.IsSoundPlaying(Id)) || (current && now!.Playing);
        Paused = current && !now!.Playing;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Set(ref bool field, bool value, [CallerMemberName] string name = "")
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Spoken)));
    }
}
