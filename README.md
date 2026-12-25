<p align="center"><img src="pictures/icon.png" width="128" alt="Gizmo icon"></p>
<h1 align="center">Gizmo</h1>
<p align="center">Play sounds and music straight into your mic, for Discord and games on Windows.</p>
<p align="center"><a href="https://github.com/r3actorx-ai/gizmo/releases/latest/download/Gizmo-Setup.exe"><b>Download Gizmo for Windows</b></a></p>

![Gizmo's sound pads and mixer](pictures/sounds.png)

## What it does

- **Sound pads.** Drop in your own sounds and play them with a click or a shortcut, even while you are in a game.
- **YouTube and Spotify.** Paste a YouTube link and it plays right away, without downloading. Link Spotify to play your playlists and liked songs.
- **SoundCloud, TikTok and Instagram.** Paste a link to a public post and Gizmo saves its sound.
- **A real mixer.** Separate volumes for your voice, the music others hear, and what you hear.
- **Your own tabs and playlists.** Mix sounds, songs and playlists, and share a playlist as one file.
- **Themes.** Eight to choose from, or pick your own colours.
- **Small updates.** Gizmo tells you about new versions and only downloads what changed.

| Your own tabs | Themes |
|---|---|
| ![A Gaming tab with sounds and a playlist](pictures/gaming.png) | ![The Grape theme](pictures/grape.png) |

## Install

1. Download [Gizmo-Setup.exe](https://github.com/r3actorx-ai/gizmo/releases/latest/download/Gizmo-Setup.exe) and open it. If your PC does not have .NET yet, the setup gets it from Microsoft.
2. If Windows shows "Windows protected your PC", choose **More info**, then **Run anyway**. This appears because Gizmo is not signed.
3. Follow the short guide when Gizmo opens.

## Your mic

Windows does not let apps play sound into a real microphone, so Gizmo needs one of these:

- **Voicemeeter:** choose *Voicemeeter Out B1* in Gizmo and in Discord. Your voice and the sounds come out together.
- **Gizmo Mic:** the guide shows you how to add it with the free [VB-CABLE](https://vb-audio.com/Cable/) driver by VB-Audio, who accept donations.

In Discord, turn off noise suppression, echo cancellation and automatic gain control. Otherwise Discord cuts out the music.

## Good to know

- Needs Windows 10 (version 2004) or newer, 64-bit. Sending YouTube and Spotify to your mic works best on Windows 11.
- Spotify needs Premium and a free Client ID. Gizmo shows you how to get one.
- Your sounds, playlists and settings stay on your PC.
- Only play and save things you are allowed to use.

## Build it yourself

You need the .NET 8 SDK, Python with Pillow, and [Inno Setup 6](https://jrsoftware.org/isinfo.php). Then run `.\build.ps1`. It makes `dist\Gizmo-Setup.exe`.

Gizmo is not connected to Discord, YouTube, Spotify, SoundCloud, TikTok, Instagram or VB-Audio.
