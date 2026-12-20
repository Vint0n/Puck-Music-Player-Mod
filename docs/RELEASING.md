# Releasing

The game's DLLs can't go in the repo, so releases are built on a machine that has Puck installed
(with its DLLs copied into `libs/`, see the README).

## 1. Prepare

1. Make sure `main` has everything for the release and the tests pass: `dotnet test tests`.
2. Bump `<Version>` in `src/PuckMusicPlayer.csproj`:
   - PATCH (0.1.0 -> 0.1.1) for fixes,
   - MINOR (0.1.1 -> 0.2.0) for new features,
   - MAJOR (0.2.0 -> 1.0.0) for changes that break saved settings or playlists.
3. Move the `Unreleased` notes in `CHANGELOG.md` under a new heading for the version and date.
4. Commit both: `git commit -am "Release v0.2.0"` and push to `main` (or merge a PR).

## 2. Build

```
dotnet build src -c Release -t:Package
```

This gives you:

| Path | What it is |
| --- | --- |
| `dist/package/PuckMusicPlayer/` | The mod folder, ready for `Puck/Plugins/` |
| `dist/PuckMusicPlayer-<version>.zip` | That folder zipped, for the GitHub release |
| `dist/workshop/content/` | What gets uploaded to the Steam Workshop |
| `dist/workshop/preview.png` | The Workshop preview image (from `build/workshop/preview.png`) |
| `dist/workshop/upload.vdf` | SteamCMD upload file, with this version as the change note |

Install the built mod once (`-t:Install -p:PuckDir=...`) and check that it loads before publishing.

## 3. Tag and publish on GitHub

```
git tag v0.2.0
git push origin v0.2.0
```

Then on GitHub: Releases -> Draft a new release -> pick the tag, paste the version's
`CHANGELOG.md` notes, attach `dist/PuckMusicPlayer-<version>.zip`, and publish.

## 4. Publish on the Steam Workshop

Puck's Workshop app id is `2994020`, and items must be **Public** or dedicated servers can't download
them. `upload.vdf` already sets both.

With [SteamCMD](https://developer.valvesoftware.com/wiki/SteamCMD):

```
steamcmd
login <your Steam username>
workshop_build_item <full path to dist/workshop/upload.vdf>
quit
```

- **First upload:** SteamCMD prints the new item's id. Put that number in
  `build/workshop/item-id.txt` and commit it, so later builds update the same item instead of
  creating a new one.
- **Updates:** with `item-id.txt` in place, build and run `workshop_build_item` again.
- If Steam asks you to accept the Workshop legal agreement, accept it on Steam and upload again.

The Workshop description comes from `build/workshop/description.txt` (Steam BBCode). Edit it there,
so it's kept with the code and goes out with the next upload.

Alternatively, the community SteamWorkshopUploader tool works too (see Puck's modding docs): put the
contents of `dist/workshop/content/` in its `WorkshopContent/<mod>/` folder and use
`dist/workshop/preview.png` as the preview.
