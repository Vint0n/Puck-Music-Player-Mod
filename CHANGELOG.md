# Changelog

All notable changes to Puck Music Player. Versions follow `MAJOR.MINOR.PATCH`
(see [docs/RELEASING.md](docs/RELEASING.md)).

## Unreleased

### Added
- Song importer: drop `.mp3` or `.ogg` files into `Puck/MusicPlayer/Import/` and they become Puck
  song folders, with name, artist and album art from the file's tags.
- Automatic drop detection for imported songs (the song's biggest build-up-and-drop).
- Client-side music player with playlists, controls and a "when to play" setting.
- Packaging for GitHub releases and the Steam Workshop.
- IMPORT tab in the player panel: open the import folder, see recent imports, and fill in missing
  covers and Spotify links for songs already in the Music folder.
- Imports look up a missing cover (iTunes, then Deezer) and a Spotify link (song.link) online.
  Can be turned off; the setting lives in `Puck/MusicPlayer/importer.json`.
