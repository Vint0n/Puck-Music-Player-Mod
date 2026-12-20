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

## Using the player

Press **F6** in game (or in the menus) to open the player panel. The other default hotkeys are
**F7** previous, **F8** play/pause and **F9** next. All of them can be changed on the panel's Hotkeys tab.

- **My music / Server music** (top right): *My music* plays your own playlists, only for you.
  *Server music* is vanilla: you hear what the server picks.
- **Playlists:** *All songs* is every song in `Puck/Music`. Create your own with NEW, then ADD SONGS.
  PLAY on a song, or PLAY THIS PLAYLIST, makes that playlist the one that plays.
- **When to play:** turn music on or off for the main menu, warmup, goals, breaks and live play, or pick a preset
  (Always, Like vanilla, Goals only, Warmup only, Main menu only). With *Jump to the drop on goals*, a goal skips to a
  song's drop like vanilla does. Pressing play where music is switched off plays anyway until you move on.
- The game's own now-playing widget keeps working, and its skip button skips your song.

Settings and playlists are saved in `Puck/MusicPlayer/settings.json` and `playlists.json`.

## Building

1. Install the [.NET SDK](https://dotnet.microsoft.com/download) (8.0 or newer).
2. Copy every DLL from `Puck/Puck_Data/Managed` into a `libs` folder at the root of this repo.
   They're the game's files, so they're git-ignored and never committed.
3. Run `dotnet build src -c Release`.
4. Run the tests with `dotnet test tests`. To also check drop detection on a real song, set
   `PUCK_SAMPLE_SONG` to a song folder with a hand-set drop, e.g. `Puck/Music/beke - 001deeper`.

The mod is built to `src/bin/Release/net4.8/PuckMusicPlayer.dll`.

The tests cover the player's logic (queue, shuffle, loop, playlists, settings) and the importer.
You can point at another folder of game DLLs with `dotnet build src -p:PuckLibs=<path>`.

## Installing for testing

1. Run Puck once so it creates its `Plugins` folder.
2. Create `Puck/Plugins/PuckMusicPlayer/` and copy `PuckMusicPlayer.dll` into it. It must be the only DLL there.
3. Start Puck and check the MODS menu. The log is at `Puck/Logs/Puck.log`.

## Versioning

Releases are tagged `vMAJOR.MINOR.PATCH` and the version lives in `src/PuckMusicPlayer.csproj`.
