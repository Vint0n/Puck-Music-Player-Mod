using System;
using System.Collections.Generic;
using PuckMusicPlayer.Player.Core;
using PuckMusicPlayer.Share;
using PuckMusicPlayer.Share.Game;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// Sharing's parts of the panel: the Share button and card on a playlist page, incoming offers and
    /// transfers at the top of every page, Paste share code in the sidebar, and a Sharing section in Settings.
    /// Owned by sharing; PlayerPanel.cs only calls these hooks.
    /// </summary>
    internal partial class PlayerPanel
    {
        private ShareService share;

        /// <summary>The playlist whose Share card is open, or null.</summary>
        private string shareCardFor;
        private long shareCardBytes;
        private int shareCardSongs;

        /// <summary>The playlist whose not-yet-imported songs are listed, or null.</summary>
        private string showPendingFor;

        private readonly Dictionary<Transfer, (List<int> Missing, long Bytes)> offerMissing = new Dictionary<Transfer, (List<int>, long)>();

        public void AttachSharing(ShareService service)
        {
            share = service;
            share.Changed += MarkDirty;
            share.OpenPlaylistInPanel = name =>
            {
                if (isOpen)
                {
                    OpenPlaylist(name);
                }
            };
        }

        partial void RenderPlaylistHeaderExtras(VisualElement header, Playlist playlist)
        {
            if (share == null)
            {
                return;
            }
            string name = playlist?.Name ?? PlayerSettings.BuiltInPlaylistName;
            bool open = string.Equals(shareCardFor, name, StringComparison.OrdinalIgnoreCase);
            header.Add(Icons.Button(IconKind.Share, () =>
            {
                if (open)
                {
                    shareCardFor = null;
                }
                else
                {
                    OpenShareCard(name);
                }
                MarkDirty();
            }, "Share this playlist", 34, active: open));
        }

        private void OpenShareCard(string name)
        {
            shareCardFor = name;
            shareCardSongs = 0;
            shareCardBytes = 0;
            foreach (string id in controller.SongIdsOf(name))
            {
                Song song = controller.FindSong(id);
                if (song?.AudioFilePath == null)
                {
                    continue;
                }
                shareCardSongs++;
                try
                {
                    shareCardBytes += new System.IO.FileInfo(song.AudioFilePath).Length;
                }
                catch (Exception e) when (e is System.IO.IOException || e is UnauthorizedAccessException)
                {
                }
            }
        }

        partial void RenderSidebarExtras(VisualElement sidebar)
        {
            if (share == null)
            {
                return;
            }
            sidebar.Add(NavItem(IconKind.Download, "Paste share code", "Add a friend's playlist", false, false, share.PasteShareCode));
            JamSession jam = share.Jam;
            if (jam != null)
            {
                string detail = !jam.InJam
                    ? "Listen together"
                    : jam.Role == JamRole.Host
                        ? "Hosting · " + (jam.Members.Count == 1 ? "just you" : jam.Members.Count + " people")
                        : "With " + jam.HostName;
                sidebar.Add(NavItem(IconKind.Share, "Jam", detail, jamCardOpen && !jam.InJam, jam.InJam, () =>
                {
                    if (jam.InJam)
                    {
                        OpenPlaylist(share.JamPlaylistName);
                    }
                    else
                    {
                        jamCardOpen = !jamCardOpen;
                        ShowPage(Page.Playlist);
                        MarkDirty();
                    }
                }));
            }
        }

        partial void RenderSettingsExtras(VisualElement container)
        {
            if (share == null)
            {
                return;
            }
            ShareSettings settings = share.Settings;
            container.Add(ToggleRow("Let other players send me playlists",
                "Players with the mod, in your server or on your Steam friends list, can offer you playlists and songs. Nothing is added unless you accept.",
                settings.AllowIncoming, () =>
                {
                    settings.AllowIncoming = !settings.AllowIncoming;
                    share.SaveSettings();
                }));
            if (settings.AllowIncoming)
            {
                container.Add(ToggleRow("Only from Steam friends", "Ignore offers from other players in your server.", settings.FriendsOnly, () =>
                {
                    settings.FriendsOnly = !settings.FriendsOnly;
                    share.SaveSettings();
                }));
            }
            VisualElement packs = SettingRow();
            packs.Add(SettingText("Song packs", "Packs you export are saved in Puck/MusicPlayer/Shared. To add a pack a friend sent you, drop the .zip in the Import folder."));
            packs.Add(Ui.Button("OPEN FOLDER", ShareService.OpenSharedFolder, false, 12));
            container.Add(packs);
        }

        partial void RenderNotices(VisualElement container)
        {
            if (share == null)
            {
                return;
            }
            if (!string.IsNullOrEmpty(share.Notice))
            {
                VisualElement row = NoticeRow();
                Label text = Ui.Label(share.Notice, 12);
                text.style.whiteSpace = WhiteSpace.Normal;
                text.style.flexGrow = 1;
                text.style.flexShrink = 1;
                if (share.NoticeIsError)
                {
                    text.style.color = Ui.ErrorTextColor;
                }
                row.Add(text);
                row.Add(Icons.Button(IconKind.Close, share.ClearNotice, "Dismiss", 26));
                container.Add(row);
            }

            HashSet<Transfer> live = new HashSet<Transfer>();
            foreach (Transfer transfer in share.VisibleTransfers())
            {
                live.Add(transfer);
                container.Add(TransferRow(transfer));
            }
            // Forget cached lookups for offers that are gone.
            foreach (Transfer old in new List<Transfer>(offerMissing.Keys))
            {
                if (!live.Contains(old) || old.State != TransferState.Offered)
                {
                    offerMissing.Remove(old);
                }
            }

            RenderJamNotices(container);

            if (page == Page.Playlist)
            {
                string viewing = viewedPlaylist ?? controller.Settings.ActivePlaylist;
                if (shareCardFor != null && string.Equals(shareCardFor, viewing, StringComparison.OrdinalIgnoreCase))
                {
                    container.Add(ShareCard(shareCardFor));
                }
                else
                {
                    shareCardFor = null;
                }
                RenderPendingSongs(container, viewing);
            }
        }

        private VisualElement TransferRow(Transfer transfer)
        {
            VisualElement row = NoticeRow();
            VisualElement text = Ui.Column();
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            row.Add(text);
            string playlist = "\"" + transfer.Playlist.Name + "\"";
            int songs = transfer.Playlist.Songs.Count;

            if (transfer.State == TransferState.Failed)
            {
                text.Add(Wrapped(playlist + (transfer.Incoming ? " from " : " to ") + transfer.PeerName + ": " + transfer.Error, 12, error: true));
                row.Add(Icons.Button(IconKind.Close, () => share.Dismiss(transfer), "Dismiss", 26));
                return row;
            }
            if (transfer.IsFinished)
            {
                text.Add(Wrapped(playlist + (transfer.Incoming ? " from " : " to ") + transfer.PeerName + ": done", 12));
                row.Add(Icons.Button(IconKind.Close, () => share.Dismiss(transfer), "Dismiss", 26));
                return row;
            }

            if (transfer.Incoming && transfer.State == TransferState.Offered)
            {
                if (!offerMissing.TryGetValue(transfer, out (List<int> Missing, long Bytes) missing))
                {
                    List<int> list = share.MissingSongs(transfer, out long bytes);
                    offerMissing[transfer] = missing = (list, bytes);
                }
                text.Add(Wrapped(transfer.PeerName + " wants to send you the playlist " + playlist, 13, bold: true));
                string detail = ShareService.Plural(songs, "song") + ". ";
                detail += missing.Missing.Count == 0
                    ? "You have all of them."
                    : missing.Missing.Count == songs
                        ? "All of them are new to you (" + ShareService.Megabytes(missing.Bytes) + ")."
                        : ShareService.Plural(missing.Missing.Count, "song") + " are new to you (" + ShareService.Megabytes(missing.Bytes) + ").";
                text.Add(Wrapped(detail, 12, muted: true));
                VisualElement buttons = Ui.Row();
                buttons.style.marginTop = 6;
                buttons.style.flexWrap = Wrap.Wrap;
                if (missing.Missing.Count > 0)
                {
                    buttons.Add(Ui.Button("GET " + ShareService.Plural(missing.Missing.Count, "SONG"), () => share.Accept(transfer, withSongs: true), true, 12));
                    buttons.Add(Ui.Button("JUST THE PLAYLIST", () => share.Accept(transfer, withSongs: false), false, 12));
                }
                else
                {
                    buttons.Add(Ui.Button("ADD PLAYLIST", () => share.Accept(transfer, withSongs: false), true, 12));
                }
                buttons.Add(Ui.Button("NO THANKS", () => share.Decline(transfer), false, 12));
                text.Add(buttons);
                return row;
            }

            string line;
            if (transfer.State == TransferState.Offered)
            {
                line = "Waiting for " + transfer.PeerName + " to accept " + playlist + "...";
            }
            else if (transfer.Incoming)
            {
                line = "Getting " + playlist + " from " + transfer.PeerName + ": song " + Math.Min(transfer.SongsDone + 1, transfer.Wanted.Count)
                    + " of " + transfer.Wanted.Count + ", " + Percent(transfer.Progress);
            }
            else
            {
                line = "Sending " + playlist + " to " + transfer.PeerName + ": " + Percent(transfer.Progress);
            }
            text.Add(Wrapped(line, 12));
            if (transfer.State == TransferState.Sending && transfer.TotalBytes > 0)
            {
                text.Add(ProgressBar(transfer.Progress));
            }
            row.Add(Icons.Button(IconKind.Close, () => share.Cancel(transfer), "Cancel", 26));
            return row;
        }

        private VisualElement ShareCard(string playlistName)
        {
            VisualElement card = NoticeRow();
            card.style.flexDirection = FlexDirection.Column;
            card.style.alignItems = Align.Stretch;

            VisualElement title = Ui.Row();
            Label heading = Ui.Label("Share \"" + playlistName + "\"", 14, bold: true);
            heading.style.flexGrow = 1;
            heading.style.flexShrink = 1;
            title.Add(heading);
            title.Add(Icons.Button(IconKind.Close, () => { shareCardFor = null; MarkDirty(); }, "Close", 26));
            card.Add(title);

            if (shareCardSongs == 0)
            {
                card.Add(Wrapped("Add some songs to this playlist first.", 12, muted: true));
                return card;
            }

            card.Add(ShareOption("Share code", "A line of text with the song names, not the music. Paste it in Discord or anywhere; "
                + "friends with the mod use Paste share code. They get the songs they already have, and the rest join once they import them.",
                Ui.Button("COPY CODE", () => share.CopyShareCode(playlistName), true, 12)));

            Button export = Ui.Button(share.IsExporting ? "SAVING..." : "EXPORT", () => share.ExportPack(playlistName), false, 12);
            export.SetEnabled(!share.IsExporting);
            card.Add(ShareOption("Song pack", "One .zip with the " + ShareService.Plural(shareCardSongs, "song") + ", covers and drops ("
                + ShareService.Megabytes(shareCardBytes) + "). Send it any way you like; your friend drops it in their Import folder.", export));

            card.Add(Ui.Label("Send to a player", 13, bold: true));
            if (!share.CanSendDirect)
            {
                card.Add(Wrapped("Sending in game needs Steam, which isn't running.", 12, muted: true));
                return card;
            }
            List<ShareTarget> targets = share.Targets();
            if (targets.Count == 0)
            {
                card.Add(Wrapped("Nobody with the mod is around yet. Players in your server and Steam friends playing Puck show up here "
                    + "when they have the mod on. Only the songs they're missing are sent.", 12, muted: true));
                return card;
            }
            foreach (ShareTarget target in targets)
            {
                VisualElement row = Ui.Row();
                row.style.marginTop = 4;
                Label who = Ui.Label(target.Name, 13);
                who.style.flexGrow = 1;
                who.style.flexShrink = 1;
                row.Add(who);
                row.Add(Ui.Label(target.InServer ? (target.IsFriend ? "Friend, in your server" : "In your server") : "Steam friend", 11, muted: true));
                Button send = Ui.Button("SEND", () => share.Send(target, playlistName), false, 12);
                send.style.marginLeft = 10;
                row.Add(send);
                card.Add(row);
            }
            return card;
        }

        private void RenderPendingSongs(VisualElement container, string playlist)
        {
            List<PendingSongs.Entry> waiting = share.Pending.For(playlist);
            if (waiting.Count == 0)
            {
                return;
            }
            bool showing = string.Equals(showPendingFor, playlist, StringComparison.OrdinalIgnoreCase);
            VisualElement card = NoticeRow();
            card.style.flexDirection = FlexDirection.Column;
            card.style.alignItems = Align.Stretch;
            VisualElement top = Ui.Row();
            Label text = Wrapped(ShareService.Plural(waiting.Count, "song") + " from the shared playlist "
                + (waiting.Count == 1 ? "isn't" : "aren't") + " in your Music folder yet. Import them and they're added here.", 12, muted: true);
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            top.Add(text);
            top.Add(Ui.Button(showing ? "HIDE" : "SHOW", () =>
            {
                showPendingFor = showing ? null : playlist;
                MarkDirty();
            }, false, 11));
            card.Add(top);
            if (showing)
            {
                foreach (PendingSongs.Entry entry in waiting)
                {
                    VisualElement row = Ui.Row();
                    row.style.marginTop = 4;
                    Label name = Ui.Label(entry.Song.DisplayName, 12);
                    name.style.flexGrow = 1;
                    name.style.flexShrink = 1;
                    row.Add(name);
                    string link = entry.Song.Link;
                    if (IsWebLink(link))
                    {
                        row.Add(Icons.Button(IconKind.Link, () => Application.OpenURL(link), "Open the song's link", 26));
                    }
                    card.Add(row);
                }
            }
            container.Add(card);
        }

        // ---------------------------------------------------------------- Jam

        private bool jamCardOpen;

        private void RenderJamNotices(VisualElement container)
        {
            JamSession jam = share.Jam;
            if (jam == null)
            {
                return;
            }
            foreach (JamInvite invite in new List<JamInvite>(jam.Invites))
            {
                VisualElement row = NoticeRow();
                VisualElement text = Ui.Column();
                text.style.flexGrow = 1;
                text.style.flexShrink = 1;
                text.Add(Wrapped(invite.HostName + " invited you to a Jam", 13, bold: true));
                text.Add(Wrapped("Listen to one queue together, in sync. Anyone can add songs and skip.", 12, muted: true));
                VisualElement answer = Ui.Row();
                answer.style.marginTop = 6;
                answer.Add(Ui.Button("JOIN", () => share.JoinJam(invite), true, 12));
                answer.Add(Ui.Button("NO THANKS", () => share.DeclineJam(invite), false, 12));
                text.Add(answer);
                row.Add(text);
                container.Add(row);
            }

            string viewing = viewedPlaylist ?? controller.Settings.ActivePlaylist;
            if (jam.InJam)
            {
                jamCardOpen = false;
                if (page == Page.Playlist && string.Equals(viewing, share.JamPlaylistName, StringComparison.OrdinalIgnoreCase))
                {
                    container.Add(JamCard(jam));
                }
                return;
            }
            if (!jamCardOpen || page != Page.Playlist)
            {
                return;
            }
            VisualElement card = NoticeRow();
            card.style.flexDirection = FlexDirection.Column;
            card.style.alignItems = Align.Stretch;
            VisualElement title = Ui.Row();
            Label heading = Ui.Label("Jam", 14, bold: true);
            heading.style.flexGrow = 1;
            title.Add(heading);
            title.Add(Icons.Button(IconKind.Close, () => { jamCardOpen = false; MarkDirty(); }, "Close", 26));
            card.Add(title);
            card.Add(Wrapped("Listen to one queue with other players who have the mod, at the same moment. Everyone can add songs from "
                + "their own library; anyone missing a song gets it from whoever added it. While the Jam runs, music plays everywhere "
                + "(your \"When to play\" setting is set aside) and goals don't jump to the drop.", 12, muted: true));
            VisualElement buttons = Ui.Row();
            buttons.style.marginTop = 8;
            Button start = Ui.Button("START A JAM", share.StartJam, true, 12);
            start.SetEnabled(share.CanSendDirect);
            buttons.Add(start);
            card.Add(buttons);
            if (!share.CanSendDirect)
            {
                card.Add(Wrapped("A Jam needs Steam, which isn't running.", 12, muted: true));
            }
            container.Add(card);
        }

        private VisualElement JamCard(JamSession jam)
        {
            VisualElement card = NoticeRow();
            card.style.flexDirection = FlexDirection.Column;
            card.style.alignItems = Align.Stretch;
            bool hosting = jam.Role == JamRole.Host;

            VisualElement title = Ui.Row();
            Label heading = Ui.Label(hosting ? "Your Jam" : jam.HostName + "'s Jam", 14, bold: true);
            heading.style.flexGrow = 1;
            heading.style.flexShrink = 1;
            title.Add(heading);
            Button leave = Ui.Button(hosting ? "END JAM" : "LEAVE", share.LeaveJam, false, 12);
            title.Add(leave);
            card.Add(title);

            List<string> names = new List<string>();
            foreach (JamMember member in jam.Members)
            {
                names.Add(member.Id == jam.Host ? member.Name + " (host)" : member.Name);
            }
            card.Add(Wrapped("Listening: " + string.Join(", ", names), 12));
            string how = "Add songs to this playlist (the + on any song) to queue them for everyone. Removing one here removes it for everyone.";
            if (!hosting)
            {
                how += " Play, pause, skip and seek control the music for everyone too.";
            }
            card.Add(Wrapped(how, 12, muted: true));
            int missing = share.JamSongsMissing;
            if (missing > 0)
            {
                card.Add(Wrapped("Getting " + ShareService.Plural(missing, "song") + " from the others...", 12, muted: true));
            }

            if (hosting)
            {
                List<ShareTarget> targets = share.Targets().FindAll(t => !jam.IsMember(t.SteamId));
                if (targets.Count == 0)
                {
                    card.Add(Wrapped("To invite people, they need the mod on and to be in your server or on your Steam friends list, playing Puck.", 12, muted: true));
                }
                foreach (ShareTarget target in targets)
                {
                    VisualElement row = Ui.Row();
                    row.style.marginTop = 4;
                    Label who = Ui.Label(target.Name, 13);
                    who.style.flexGrow = 1;
                    who.style.flexShrink = 1;
                    row.Add(who);
                    row.Add(Ui.Button("INVITE", () => share.InviteToJam(target), false, 12));
                    card.Add(row);
                }
            }
            return card;
        }

        private static bool IsWebLink(string link)
        {
            return Uri.TryCreate(link, UriKind.Absolute, out Uri uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
        }

        private static VisualElement ShareOption(string name, string description, Button button)
        {
            VisualElement row = Ui.Row();
            row.style.marginTop = 6;
            row.style.marginBottom = 8;
            VisualElement text = Ui.Column();
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.style.marginRight = 10;
            text.Add(Ui.Label(name, 13, bold: true));
            text.Add(Wrapped(description, 12, muted: true));
            row.Add(text);
            row.Add(button);
            return row;
        }

        private static VisualElement NoticeRow()
        {
            VisualElement row = Ui.Row();
            Ui.SetPadding(row.style, 10f);
            row.style.marginLeft = 20;
            row.style.marginRight = 20;
            row.style.marginTop = 10;
            row.style.backgroundColor = new Color(0.25f, 0.55f, 1f, 0.12f);
            Ui.SetRadius(row.style, 8f);
            return row;
        }

        private static Label Wrapped(string text, int size, bool bold = false, bool muted = false, bool error = false)
        {
            Label label = Ui.Label(text, size, bold, muted);
            label.style.whiteSpace = WhiteSpace.Normal;
            if (error)
            {
                label.style.color = Ui.ErrorTextColor;
            }
            return label;
        }

        private static VisualElement ProgressBar(float progress)
        {
            VisualElement track = new VisualElement();
            track.style.height = 4;
            track.style.marginTop = 6;
            track.style.backgroundColor = Ui.TrackColor;
            Ui.SetRadius(track.style, 2f);
            VisualElement fill = new VisualElement();
            fill.style.height = 4;
            fill.style.width = Length.Percent(Mathf.Clamp01(progress) * 100f);
            fill.style.backgroundColor = Ui.AccentColor;
            Ui.SetRadius(fill.style, 2f);
            track.Add(fill);
            return track;
        }

        private static string Percent(float progress)
        {
            return Mathf.RoundToInt(Mathf.Clamp01(progress) * 100f) + "%";
        }
    }
}
