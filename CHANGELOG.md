# Changelog

All notable changes to Puck Music Player. Versions follow `MAJOR.MINOR.PATCH`
(see [docs/RELEASING.md](docs/RELEASING.md)).

## Unreleased

### Added
- A queue like Spotify's: Add to queue on any song, a Queue page with drag to reorder, and the shuffled order shown.
  In a Jam the queue is shared, and anyone can reorder it.
- Jam: listen to one shared queue with other players who have the mod, in sync. Anyone can add songs (missing ones are
  copied from whoever added them), remove them, and play, pause, skip or seek for everyone.
- Sharing playlists and songs with other players who have the mod: a share code to paste anywhere
  (song names only), a song pack zip with the music, or sending straight to a player in your server
  or a Steam friend in Puck over Steam's peer-to-peer networking. Only missing songs are sent, and
  nothing arrives without the receiver accepting.
- Song importer: drop `.mp3` or `.ogg` files into `Puck/MusicPlayer/Import/` and they become Puck
  song folders, with name, artist and album art from the file's tags.
- Automatic drop detection for imported songs (the song's biggest build-up-and-drop).
- Client-side music player with playlists, controls and a "when to play" setting.
- Packaging for GitHub releases and the Steam Workshop.
- IMPORT tab in the player panel: open the import folder, see recent imports, and fill in missing
  covers and Spotify links for songs already in the Music folder.
- Imports look up a missing cover online (iTunes, then Deezer) and add a Spotify search link.
  Can be turned off; the setting lives in `Puck/MusicPlayer/importer.json`.
- Remove songs from your files with the trash icon on a song row. Removed songs can be restored
  from the Add songs page for 7 days.

- Volume controls like Spotify's: volume normalisation with Quiet/Normal/Loud levels, and a
  six-band equalizer with presets you can save.

### Changed
- Drop detection picks the biggest drop instead of the first loud moment: the intro's beat and a
  verse after a quiet bridge no longer win.
