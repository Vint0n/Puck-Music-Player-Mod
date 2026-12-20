# Changelog

All notable changes to Puck Music Player. Versions follow `MAJOR.MINOR.PATCH`
(see [docs/RELEASING.md](docs/RELEASING.md)).

## Unreleased

### Added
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
