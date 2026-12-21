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

Open the music player panel, go to the **IMPORT** tab and press **OPEN IMPORT FOLDER**, or open
`Puck/MusicPlayer/Import/` yourself (the mod creates it on first run). Drop `.mp3` or `.ogg` files in, even
while the game is running. A few seconds later each one is in `Puck/Music/` as a proper song:

- the name and artist come from the file's tags, or from a file name like `Artist - Title.mp3`;
- the album art comes from the file, or from an image with the same name next to it, or else it's
  looked up online (iTunes, then Deezer);
- a **Spotify link** is added: a Spotify search for the song's artist and title, one click from the track;
- the **drop** (where goal music starts) is found automatically: the biggest build-up-and-drop in the song.

The online lookups send the song's artist and title to those services. Turn them off in the
Add songs page or in Settings ("Find missing covers and Spotify links online") if you'd rather not. The Add songs page can
also fill in covers and links for songs you already have, and lists recent imports.

To remove a song, click the trash icon on its row, then click again to confirm. Its files move
to `Puck/MusicPlayer/Removed/`, and you can restore it from the Add songs page for a week before
they're deleted. Removing the song that's playing takes effect when it stops.

## Volume controls
Settings > Sound has Spotify-style volume controls:

- **Volume normalisation** plays every song at about the same loudness. Each song's loudness
  (LUFS, like Spotify) is measured when it's imported, or in the background for songs you
  already have, and remembered in `Puck/MusicPlayer/loudness.json`.
- **Volume level**: Quiet (-23 LUFS), Normal (-14) or Loud (-11). Quiet and Normal never push a song
  into distortion; Loud may, and a soft limiter keeps it from clipping.
- **Equalizer**: six bands from 60 Hz to 15 kHz, ±12 dB. Drag the dots, pick a preset, save
  your own, or reset. Settings live in `Puck/MusicPlayer/sound.json`.

These apply to the music only, in the arena speakers and dry alike.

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

## The queue

**Add to queue** on any song puts it in *Next in queue*: those songs play next, before the rest of the playlist. The
**Queue** page (sidebar, or the queue button by the volume) shows what's playing, your queued songs, and what's next
from the playlist, in play order. Drag songs by their handle to reorder, or remove them. With shuffle on, the playlist
part is the shuffled order, and it's shuffled again every time the playlist starts over.

## Sharing playlists

Open a playlist and press the **Share** button in its header. There are three ways to share:

- **Share code:** copies a line of text (starting `PMP1-`) with the playlist's song names, drops, links and cover song, but no music or images.
  Paste it in Discord or anywhere. Your friend copies it and clicks **Paste share code** in the sidebar: they get a
  playlist of the songs they already have, and the songs they're missing join it by themselves once they import them.
- **Song pack:** saves one `.zip` with the songs, their covers and drops, and the playlist's cover image, in `Puck/MusicPlayer/Shared/`. Send it any way
  you like. Your friend drops the zip in their `Import` folder and gets the songs and the playlist. Any zip of mp3s works too.
- **Send to a player:** players with the mod in your server, and Steam friends playing Puck with the mod, are listed.
  Click **Send** and they get an offer at the top of their player panel (and a line in chat). They choose to get the
  songs they're missing, just the playlist, or nothing (the playlist's cover comes either way). Songs go straight between you over Steam's own networking,
  not through the game server, and only the songs they don't have are sent.

### Jam

A Jam is listening together, like Spotify's Jam. Click **Jam** in the sidebar, then **Start a Jam**, and invite players
from the list (the same people as for sending). They get an invite in chat and on their panel.

- The Jam has one shared queue, on the **Queue** page. **Add to queue** on any song queues it for everyone; anyone can
  drag songs to reorder or remove them. Anyone who doesn't have a queued song gets it from whoever added it.
- Everyone hears the same song at the same spot. The host's player is the clock, and everyone else follows it.
  Play, pause, skip and seek from anyone apply to everyone.
- During a Jam, music plays wherever you are in the game (your "When to play" setting is set aside), and goals don't
  jump to the drop. Leaving, or the host ending it, puts your music back as it was.

In **Settings → Sharing** you can turn off offers from other players, or only accept them from Steam friends.
Only share music you're allowed to share.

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
