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

## Adding songs

Drop `.mp3` or `.ogg` files into `Puck/MusicPlayer/Import/` (the mod creates it on first run), even
while the game is running. A few seconds later each one is in `Puck/Music/` as a proper song:

- the name and artist come from the file's tags, or from a file name like `Artist - Title.mp3`;
- the album art comes from the file, or from an image with the same name next to it;
- the **drop** (where goal music starts) is found automatically: the biggest build-up-and-drop in the song.

Files that can't be imported end up in `Import/Failed/` with a note saying why. `Puck/Logs/Puck.log`
lists every import.

## Building

1. Install the [.NET SDK](https://dotnet.microsoft.com/download) (8.0 or newer).
2. Copy every DLL from `Puck/Puck_Data/Managed` into a `libs` folder at the root of this repo.
   They're the game's files, so they're git-ignored and never committed.
3. Run `dotnet build src -c Release`.
4. Run the tests with `dotnet test tests`. To also check drop detection on a real song, set
   `PUCK_SAMPLE_SONG` to a song folder with a hand-set drop, e.g. `Puck/Music/beke - 001deeper`.

The mod is built to `src/bin/Release/net4.8/PuckMusicPlayer.dll`.
You can point at another folder of game DLLs with `dotnet build src -p:PuckLibs=<path>`.

## Installing for testing

1. Run Puck once so it creates its `Plugins` folder.
2. Create `Puck/Plugins/PuckMusicPlayer/` and copy `PuckMusicPlayer.dll` into it. It must be the only DLL there.
3. Start Puck and check the MODS menu. The log is at `Puck/Logs/Puck.log`.

## Versioning

Releases are tagged `vMAJOR.MINOR.PATCH` and the version lives in `src/PuckMusicPlayer.csproj`.
