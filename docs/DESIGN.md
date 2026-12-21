# Design notes

These are the findings from decompiling Puck's music code (`Puck.dll`, `Puck.Core.dll`, `Puck.UI.dll`),
and the design for the mod that follows from them.

## How vanilla Puck plays music

### The Music folder
`SongLibrary` loads every subfolder of `./Music` (override: `--musicPath`). It watches the folder,
so songs added while the game runs are picked up without a restart.

Each subfolder is one song (`Song` class):

| File | Rule |
| --- | --- |
| Audio | The first `.mp3` or `.ogg` in the folder. Required. |
| Cover | The first `.png`, `.jpg` or `.jpeg`. Optional. |
| Config | The first `.json`. Optional. |

The file names themselves don't matter. **The folder name is the song's id.** That id is what the server
sends to clients, and it must fit in 64 UTF-8 bytes or the song is skipped.

`song.json` (`SongConfig`):

```json
{
    "artist": "beke",
    "name": "001deeper",
    "link": "https://open.spotify.com/track/...",
    "drop": "1:02"
}
```

- `name` falls back to the folder name, `artist` to empty.
- `link` must be http or https. The game shows a Spotify or SoundCloud button for it.
- `drop` is `seconds` or `m:ss`. **Only songs with a drop are used for goal music.** On a goal, the
  game jumps to the drop, timed so the drop hits when the replay starts.
- `length` is only used by dedicated servers that have no audio file.

### Who decides what plays
- `AudioManager` is a network singleton. It holds a `NetworkVariable<MusicState>` with the song id,
  position, and whether it's playing.
- **Online:** the server (`MusicSession`) picks songs and publishes `MusicState`. Each client looks up
  the song id in **its own** Music folder and plays its local copy. If a client doesn't have that song,
  it plays nothing. The in-game skip button does nothing on clients.
- **Main menu / offline:** `AudioManager` isn't spawned, so the client shuffles its own library locally.
- Moderators can use `/music list | play | seek | pause | resume | next` to change it for everyone.

### When it plays
`StandardGameMode.Server_ApplyMusicForGamePhase` runs on every phase change:

- `Play`: music pauses.
- `BlueScore` / `RedScore`: jump to a song's drop (see above).
- Any other phase (`Warmup`, `PreGame`, `FaceOff`, `Replay`, `Intermission`, `GameOver`, `PostGame`):
  resume, or start the next song if the current one would end before the break does.

Clients see the phase through `GlobalStateManager.GameState` and the `GameStateChanged` event,
and goals through `GoalScored`. That's all a client-side player needs.

### Mods
- Puck loads `Plugins/<folder>/` (and Steam Workshop items). It takes the **first DLL** in the folder
  and creates the first class that implements `IPuckPlugin` (`bool OnEnable()`, `bool OnDisable()`).
  So the mod has to be a single DLL with no extra dependency DLLs.
- Harmony 2 (`0Harmony.dll`) ships with the game.
- NLayer (mp3) and NVorbis (ogg) ship with the game too, so decoding needs no extra libraries.

## Mod design

### 1. Importer (`src/Import/`)
- `ImportService` watches `Puck/MusicPlayer/Import/` (and polls every second, since watchers miss
  events on some drives). A file is imported once it has stopped changing for a second and no other
  program has it open, so half-copied files are left alone.
- Each `.mp3` or `.ogg` becomes `Puck/Music/<Artist - Title>/`:
  - Name: artist and title from the ID3 tags, else `Artist - Title` from the file name, else the
    file name. Characters Windows rejects are removed, the name is cut to 61 UTF-8 bytes (the sync
    limit), and clashes become `Name (2)`, `Name (3)`, ...
  - `song.mp3` / `song.ogg`: a copy of the file. The original is deleted afterwards.
  - `song.json`: `artist`, `name` and `drop`.
  - `cover.jpg` / `cover.png`: the embedded front cover (ID3 `APIC`), or an image with the same
    name next to the audio file (`My Song.jpg` beside `My Song.mp3`), or one found online (below).
  - `link` in `song.json`: a Spotify search link for "artist title" (needs no lookup).
- **Online cover lookup** (`SongInfoLookup`, on by default, `importer.json` -> `lookUpOnline`): services
  that need no account or key. iTunes Search finds the track's 600x600 art, with Deezer search as a
  fallback. A result is only used when its title and artist match ours, ignoring "(feat. ...)",
  "- Remastered" and accents, since a wrong cover is worse than none. Requests are spaced per service,
  and any failure just means the song is imported without a cover.
- Exact Spotify track links would need Spotify's Web API, which requires a developer account and key.
  song.link's free API, which could translate an Apple Music or Deezer link into a Spotify one, now
  answers `PUBLIC_API_ACCESS_DEPRECATED`, so the importer uses search links instead.
- The folder is built in `Puck/MusicPlayer/.staging/` and moved into `Music` in one step, so Puck
  never loads a half-written song. If `Music` is on another drive (`--musicPath`), the folder is
  built in place and the audio file is renamed into place last.
- Files that can't be imported move to `Import/Failed/` with a `.txt` saying why.
- `Id3Reader` is a small parser written for the mod (ID3v2.2 to 2.4, plus ID3v1), so the mod stays
  one DLL. Decoding uses the game's own `AudioUtils.Open` (NLayer and NVorbis).

#### Drop detection (`DropDetector`)
Like a visualizer's beat detection, but on a loudness envelope instead of a full spectrum:

1. Decode the whole song and cut it into ~46 ms windows. Each window gets two energies: the full
   signal and the bass (2-pole low-pass at 150 Hz). Both are normalised and averaged.
2. Score every moment *t* by `log(1 + contrast) * loudness² * sustain`:
   - contrast: energy of the next 16 s over the previous 8 s, capped at 3 (plus a sliver of the
     uncapped value, so the true start of a drop beats the seconds right after it);
   - loudness: the next 16 s relative to the song's loud level (90th percentile);
   - sustain: the share of those 16 s that stays above 70% of the loud level.
3. Each candidate is snapped to its onset within a second: the first moment the energy is halfway
   up to the drop's level, so the drop lands on the first hit rather than the loudest kick after it.
4. The beat coming in during the first 15 s is an intro, not the drop: it scores 30% less.
5. Many songs repeat their main drop at the same size. If several candidates score within 8% of the
   best, the earliest one past the intro wins, since that's the drop people know the song by.

So a drop is the biggest, longest, bass-heavy section that starts after something quieter. The low
contrast cap and the squared loudness matter: with a cap of 10, a verse returning after a near-silent
bridge won on contrast alone (bad guy picked 1:28), and with a 15% tie rule the intro's beat won
over a bigger later drop (Pump It picked 0:07). Results against hand-set drops:

| Song | Hand-set | Found |
| --- | --- | --- |
| beke - 001deeper (4:06) | 1:02 | 1:02.2 |
| test song (6:42, two near-equal drops) | ~2:31 | 2:31.8 |
| Black Eyed Peas - Pump It | 3:07 (or 2:30) | 3:06.3 |
| Billie Eilish - bad guy | 2:00 (or 2:31) | 2:00.9 |

A 4-minute song takes about 2 seconds, on the import thread. Songs with no clear drop get no `drop`
field (Puck then never uses them for goals).

#### Removing songs (`SongRemover`)
The trash button on a song row moves the song's folder from `Music/` to `MusicPlayer/Removed/`
(with a `removed.txt` noting its id and when), and Puck's watcher drops it from the library. The
Add songs page lists removed songs with Restore and Delete buttons; anything older than 7 days is deleted
when the game starts. The game keeps the playing song's audio file open and Windows won't move an
open file, so removing the playing song is queued (`Removed/pending.txt`) and retried every second
by the import thread until the file is free.

#### Editing drops later
Puck only reloads a song when one of its file paths changes, so `SongFolder.SetDrop` writes the new
json under the other name (`song.json` <-> `info.json`) and deletes the old one. Puck's watcher then
reloads the song. `ImportService.RedetectDrop(folder)` runs detection again for an existing song.

### 2. Client-side playback
- A setting picks the **source**: *My music* or *Server music*.
- *Server music* is vanilla behaviour.
- *My music*: Harmony prefixes on `MusicPlayback.Client_ApplyMusicState` and
  `Client_ApplyForcedMusicState` stop the client from following the server. The mod's own player
  then plays from the user's playlists, on the game's music mixer group so the Music volume slider
  still works, and on the arena speakers like vanilla.
- Nothing is sent to the server, so other players are unaffected.

### 3. When to play
Each context can be switched on or off:

| Context | Phases |
| --- | --- |
| Main menu | not connected |
| Warmup | `Warmup` |
| Goals | `BlueScore`, `RedScore`, `Replay` (starts at the song's drop) |
| Breaks | `PreGame`, `FaceOff`, `Intermission`, `GameOver`, `PostGame` |
| During play | `Play` |

Presets: **Always** (everything on), **Vanilla** (everything but *During play*), **Goals only**,
**Warmup only**, **Main menu only**.

### 4. Player and playlists
- Controls: play/pause, next, previous, seek, loop (off / one / all), shuffle.
- Playlists: create, rename, delete, add and remove songs, reorder. A built-in *All songs* playlist.
- Saved as JSON in `Puck/MusicPlayer/` (`settings.json`, `playlists.json`).
- An in-game panel built with Unity UI Toolkit (the game's UI framework), plus rebindable hotkeys.

### Queue (`PlayQueue`)
The play order has two parts: *Next in queue* (songs added with Add to queue, played first, in the order added) and
the playlist's order from the current song on (shuffled when shuffle is on; each loop is a new shuffle). Both can be
reordered and trimmed from the Queue page. A queued song playing doesn't move the playlist's position, so the
playlist carries on where it was; Previous from a queued song goes back to the playlist's song.

### 5. Sharing (`src/Share/`)
Three ways, all using the same matching: a shared song is found in the listener's library by folder name, else by
artist and title with case, accents and punctuation ignored (`SongKey`, `LibraryMatcher`).

- **Share code** (`ShareCode`): the playlist's songs as compact json (`[artist, name, drop, link, id]`), deflated, in
  url-safe base64, after `PMP1-`. No audio, so 25 songs fit in a Discord message. Pasting builds the playlist from the
  songs the listener has; the rest go in `share.json` (`PendingSongs`) and are added when a matching song turns up.
- **Song pack** (`SongPack`, `Zip`): a zip with `puck-music-pack.json` (the playlist) and each song folder as it is in
  `Puck/Music`, so drops and covers come along. The mod writes and reads zips itself (stored entries; deflated ones
  from other tools are read too) so it stays one DLL. Zips dropped in `Import/` are installed by `ShareService` on its
  own thread; the importer ignores zips. A folder in the zip with one mp3 or ogg is a song folder; loose mp3s are put
  in `Import/` for the importer. Songs the listener has are skipped. Entry paths are never trusted (`..`, absolute
  paths and `__MACOSX` are ignored; folder names go through the same sanitising as imports).
- **Direct send** (`ShareProtocol`, `SteamShareTransport`): Steam's `ISteamNetworkingMessages`, relayed by Steam, on
  the mod's own channel. Puck's game traffic uses Unity Transport, not this API, and the game server is not involved,
  so it works on vanilla servers and between friends in the menus.
  1. Every 10 s the mod says `Hello` to players in the server and Steam friends playing Puck. Those who answer have the mod.
  2. `Offer`: the playlist with each song's json fields and audio size. The receiver's panel shows it, with how many
     songs are new to them.
  3. `Accept` lists the songs wanted (empty: just the playlist), or `Decline`. Nothing is sent before that.
  4. Per song: `FileStart` (json, cover, then audio) and 64 KB `Chunk`s, reliable and in order. Each file is checked
     against the size offered and caps (200 MB audio, 64 KB json, 16 MB cover); file names are fixed by the receiver.
     A song is built in `.share-staging/` and moved into `Puck/Music` when complete. `Done` ends it; then the playlist is made.
  Offers expire after 3 minutes and a stalled transfer fails after 45 s. Steam sessions are accepted only from
  friends and players in the same server (settings: off, or friends only). Steam's default 256 KB/s send cap is
  raised to 4 MB/s, which is safe because Puck doesn't use these sockets.
#### Jam (`JamSession`, `ShareService.Jam.cs`)
Players with the mod listen to one queue in sync. It rides on the same Steam messages (type bytes 100 and up).
- The **host** is the authority. Members send `Join`, `Add`, `Remove`, `Control` (play/pause, next, previous, seek,
  play entry) and a `Keepalive` every 5 s. The host applies them and broadcasts a `Snapshot` (members and queue) on
  every change and `Playback` (entry, position, playing) on every song or play change and every 2 s.
  Silent members are dropped after 30 s; members give up on a silent host after 15 s.
- The shared queue replaces the active playlist while the Jam runs (`MusicController.SetJamSongs`), so the mini
  player and hotkeys work on it, and the Queue page shows it. Add to queue becomes `Add`, dragging becomes `Move`.
  Picking a song plays it for everyone if it's queued, and queues it if not; local shuffle is off during a Jam.
- Each queue entry records who added it. A member without the song sends `Fetch` to that player, who offers it with
  the share protocol's Jam flag; Jam offers from members are accepted without asking and make no playlist.
- Members follow the host: `MusicController.PlayAt` starts the song at the host's position plus half the Steam ping
  and the time since the message arrived. After that they're only re-seeked when more than 1 s off, with 3 s to
  settle after each seek. Their buttons go to the host through `MusicController.Remote`.
- `MusicController.JamActive` makes music play in every context, even with Server music selected, and skips the goal
  drop jump, which would pull one player out of step.

### 6. Volume controls (`src/Player/Audio/`)
`SoundSystem` puts a `MusicEffects` filter (OnAudioFilterRead) on every AudioSource in Puck's
`MusicOutput`, through a postfix on `MusicOutput.RebuildSourceLists`, so the arena speakers and dry
mode both get it. Each frame the main thread publishes one immutable `SoundSnapshot` (an
`EqualizerCurve` and a linear gain) that the filters read on the audio thread; each source keeps
its own filter memory and ramps gain changes over ~45 ms.

- Loudness is BS.1770 integrated loudness with gating (`LoudnessMeter`), checked against EBU 3341
  and ffmpeg's ebur128 (Pump It: -8.19 here vs -8.2 LUFS). The importer measures it in the same
  decode as the drop; other songs are measured on a lowest-priority thread, the playing song first.
- Gain = target - loudness, capped at 1 dB below the song's peak for Quiet and Normal. Loud
  ignores the peak and relies on the soft limiter (identity below 0.89, tanh above).
- The equalizer is six RBJ peaking filters (Q 0.9). The graph draws the real response.

## Caveats
- **Hosting:** if a player hosts a server, their imported songs are in their `Puck/Music`, so the
  server can pick them for everyone. Players who don't have those songs hear nothing for that song.
  That's how vanilla works too, but importing makes it more likely.
- Any game update can change these internals. The Harmony patches are kept small and in one place
  so they're quick to fix.
