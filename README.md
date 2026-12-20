# Puck Music Player

A client-side music player mod for [Puck](https://store.steampowered.com/app/2994020/Puck/).

Vanilla Puck plays the songs in `Puck/Music` and the server decides which song everyone hears.
This mod lets each player listen to their own music instead:

- Drop mp3 files into an import folder and the mod turns them into proper `Puck/Music` songs
  (`song.mp3`, `song.json`, `cover.jpg`).
- Skip, pause, loop, shuffle, and build playlists, from an in-game panel or hotkeys.
- Choose when music plays: always, like vanilla, only on goals, only in warmup, only in the menu, or any mix.
- Switch between your own music and the server's music at any time.

> Status: early development. See [docs/DESIGN.md](docs/DESIGN.md) for how it works and what's planned.

## Building

1. Install the [.NET SDK](https://dotnet.microsoft.com/download) (8.0 or newer).
2. Copy every DLL from `Puck/Puck_Data/Managed` into a `libs` folder at the root of this repo.
   They're the game's files, so they're git-ignored and never committed.
3. Run `dotnet build src -c Release`.

The mod is built to `src/bin/Release/net4.8/PuckMusicPlayer.dll`.
You can point at another folder of game DLLs with `dotnet build src -p:PuckLibs=<path>`.

## Installing

**From the Steam Workshop:** subscribe to Puck Music Player, then turn it on in Puck's MODS menu.

**From a GitHub release:**
1. Run Puck once so it creates its `Plugins` folder.
2. Download `PuckMusicPlayer-<version>.zip` from the [releases page](https://github.com/Vint0n/Puck-Music-Player-Mod/releases).
3. Unzip it into `Puck/Plugins/`, so you get `Puck/Plugins/PuckMusicPlayer/PuckMusicPlayer.dll`.
   (For Steam that's usually `C:\Program Files (x86)\Steam\steamapps\common\Puck\Plugins`.)
4. Start Puck and check that Puck Music Player is on in the MODS menu.

To uninstall, delete the `Puck/Plugins/PuckMusicPlayer` folder. Songs you imported stay in `Puck/Music`.

**From source:** build as above, then copy the DLL straight into your game with

```
dotnet build src -c Release -t:Install -p:PuckDir="C:\Program Files (x86)\Steam\steamapps\common\Puck"
```

Restart Puck after installing. The log is at `Puck/Logs/Puck.log`, and the mod's lines start with `PuckMusicPlayer`.

## Releasing

Versions follow `MAJOR.MINOR.PATCH`. The version lives in `src/PuckMusicPlayer.csproj` and releases
are tagged `vMAJOR.MINOR.PATCH`. The full checklist, including the Steam Workshop upload, is in
[docs/RELEASING.md](docs/RELEASING.md). In short:

```
dotnet build src -c Release -t:Package
```

builds `dist/PuckMusicPlayer-<version>.zip` for GitHub and `dist/workshop/` for the Steam Workshop.
