using System;
using PuckMusicPlayer.Player.Core;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>The Settings page: a row of tabs, each with a short list of options.</summary>
    internal partial class PlayerPanel
    {
        private static readonly (PlayContext Context, string Name, string Description)[] ContextRows =
        {
            (PlayContext.MainMenu, "Main menu", "In the menus, before you join a server"),
            (PlayContext.Warmup, "Warmup", "Warmup and practice"),
            (PlayContext.Goals, "Goals", "After a goal and during its replay"),
            (PlayContext.Breaks, "Breaks", "Before the game, face-offs, intermission and game over"),
            (PlayContext.DuringPlay, "During play", "While the puck is live"),
        };

        private static readonly (ContextPreset Preset, string Name)[] PresetButtons =
        {
            (ContextPreset.Always, "Always"),
            (ContextPreset.Vanilla, "Like vanilla"),
            (ContextPreset.GoalsOnly, "Goals only"),
            (ContextPreset.WarmupOnly, "Warmup only"),
            (ContextPreset.MainMenuOnly, "Main menu only"),
        };

        private Func<HotkeySettings, string> rebindGetter;
        private Action<HotkeySettings, string> rebindSetter;
        private int rebindEndedFrame = -1;

        /// <summary>True while a hotkey is being rebound, and on the frame it was, so the new key doesn't also fire.</summary>
        public bool IsRebinding => rebindSetter != null || rebindEndedFrame == Time.frameCount;

        /// <summary>The tabs along the top of the Settings page. Each shows only its own options, so nothing needs a long scroll.</summary>
        private enum SettingsTab
        {
            Playback,
            SoundAndMiniPlayer,
            Hotkeys,
            AddingSongs,
            Colors,
            Sharing,
        }

        private static readonly (SettingsTab Tab, IconKind Icon, string Name)[] SettingsTabs =
        {
            (SettingsTab.Playback, IconKind.Play, "Playback"),
            (SettingsTab.SoundAndMiniPlayer, IconKind.Music, "Sound & mini player"),
            (SettingsTab.Hotkeys, IconKind.Keyboard, "Hotkeys"),
            (SettingsTab.AddingSongs, IconKind.Folder, "Adding songs"),
            (SettingsTab.Colors, IconKind.Palette, "Colors"),
            (SettingsTab.Sharing, IconKind.Share, "Sharing"),
        };

        private SettingsTab settingsTab = SettingsTab.Playback;

        private void RenderSettingsPage()
        {
            VisualElement top = Ui.Column();
            top.style.flexShrink = 0;
            top.style.paddingLeft = 20;
            top.style.paddingRight = 20;
            top.style.paddingTop = 20;
            content.Add(top);

            Label title = Ui.Label("Settings", 28, bold: true);
            title.style.marginBottom = 12;
            top.Add(title);

            VisualElement tabs = Ui.Row();
            tabs.style.flexWrap = Wrap.Wrap;
            tabs.style.paddingBottom = 10;
            tabs.style.borderBottomWidth = 1;
            tabs.style.borderBottomColor = Ui.Overlay(0.08f);
            foreach ((SettingsTab tab, IconKind icon, string name) in SettingsTabs)
            {
                tabs.Add(SettingsTabButton(tab, icon, name));
            }
            top.Add(tabs);

            // One scroll view per tab, so each tab keeps its own scroll position across redraws.
            ScrollView scroll = new ScrollView(ScrollViewMode.Vertical) { name = "Settings" + settingsTab };
            scroll.style.flexGrow = 1;
            scroll.style.flexShrink = 1;
            scroll.style.minHeight = 0;
            scroll.horizontalScrollerVisibility = ScrollerVisibility.Hidden;
            Ui.SetPadding(scroll.contentContainer.style, 20f);
            scroll.contentContainer.style.paddingTop = 6;
            content.Add(scroll);

            switch (settingsTab)
            {
                case SettingsTab.Playback:
                    RenderPlaybackSettings(scroll);
                    break;
                case SettingsTab.SoundAndMiniPlayer:
                    RenderSoundSettings(scroll);
                    break;
                case SettingsTab.Hotkeys:
                    RenderHotkeySettings(scroll);
                    break;
                case SettingsTab.AddingSongs:
                    scroll.Add(SectionTitle("Import folder"));
                    scroll.Add(ChoiceRow("Import folder",
                        "Drop mp3 or ogg files here, even while the game runs. They show up in All songs a few seconds later.",
                        ("Open import folder", false, OpenImportFolderFromButton)));
                    RenderImportSettings(scroll);
                    break;
                case SettingsTab.Colors:
                    RenderColorSettings(scroll);
                    break;
                case SettingsTab.Sharing:
                    RenderSettingsExtras(scroll);
                    if (scroll.contentContainer.childCount == 0)
                    {
                        scroll.Add(SectionTitle("Sharing"));
                        scroll.Add(Note("Sharing isn't available in this build."));
                    }
                    break;
            }
        }

        private VisualElement SettingsTabButton(SettingsTab tab, IconKind icon, string name)
        {
            bool selected = settingsTab == tab;
            VisualElement button = Ui.Row();
            button.style.flexShrink = 0;
            button.style.paddingLeft = 12;
            button.style.paddingRight = 14;
            button.style.paddingTop = 7;
            button.style.paddingBottom = 7;
            button.style.marginRight = 6;
            button.style.marginBottom = 4;
            Ui.SetRadius(button.style, 16f);
            Color normal = selected ? Ui.TextColor : Ui.Overlay(0.08f);
            button.style.backgroundColor = normal;
            Color ink = selected ? Ui.WindowColorOpaque : Ui.TextColor;
            button.Add(Icons.Image(icon, ink, 14));
            Label label = Ui.Label(name, 13, bold: true);
            label.style.color = ink;
            label.style.marginLeft = 6;
            label.pickingMode = PickingMode.Ignore;
            button.Add(label);
            if (!selected)
            {
                button.RegisterCallback<PointerEnterEvent>(_ => button.style.backgroundColor = Ui.Overlay(0.14f));
                button.RegisterCallback<PointerLeaveEvent>(_ => button.style.backgroundColor = normal);
            }
            button.RegisterCallback<ClickEvent>(_ => Ui.Safe(() =>
            {
                if (settingsTab == tab)
                {
                    return;
                }
                EndRebind();
                settingsTab = tab;
                MarkDirty();
            }));
            return button;
        }

        private void RenderPlaybackSettings(VisualElement scroll)
        {
            PlayerSettings settings = controller.Settings;

            scroll.Add(SectionTitle("Music"));
            MusicSource source = settings.Source;
            scroll.Add(ChoiceRow("Whose music plays",
                source == MusicSource.MyMusic
                    ? "Your playlists, only for you. Other players don't hear it."
                    : "Whatever the server picks, like vanilla. Your playlists and controls are paused.",
                ("My music", source == MusicSource.MyMusic, () => controller.SetSource(MusicSource.MyMusic)),
                ("Server music", source == MusicSource.Server, () => controller.SetSource(MusicSource.Server))));

            scroll.Add(SectionTitle("When to play"));
            if (source != MusicSource.MyMusic)
            {
                scroll.Add(Note("These apply to My music. With Server music, the server decides when music plays."));
            }
            PlayContexts playWhen = settings.PlayWhen;
            ContextPreset? preset = playWhen.MatchingPreset();
            VisualElement presets = Ui.Row();
            presets.style.flexWrap = Wrap.Wrap;
            presets.style.marginBottom = 8;
            foreach ((ContextPreset value, string name) in PresetButtons)
            {
                Button button = Ui.Button(name, () => controller.ApplyPreset(value), preset == value, 12);
                button.style.marginBottom = 6;
                presets.Add(button);
            }
            scroll.Add(presets);
            PlayContext current = controller.CurrentContext;
            foreach ((PlayContext context, string name, string description) in ContextRows)
            {
                bool allowed = playWhen.Allows(context);
                scroll.Add(ToggleRow(name + (context == current ? "  (you are here)" : string.Empty), description, allowed,
                    () => controller.SetContext(context, !allowed)));
            }

            scroll.Add(SectionTitle("On a goal"));
            bool jump = settings.JumpToDropOnGoals;
            scroll.Add(ChoiceRow("When someone scores",
                jump
                    ? "Skips to a song's drop so it hits during the replay, like vanilla. Needs Goals on, and songs with a drop."
                    : "The song just keeps playing. No skip and no jump to the drop.",
                ("Jump to the drop", jump, () => controller.SetJumpToDrop(true)),
                ("Keep playing", !jump, () => controller.SetJumpToDrop(false))));
        }

        private void RenderSoundSettings(VisualElement scroll)
        {
            PlayerSettings settings = controller.Settings;

            scroll.Add(SectionTitle("Sound"));
            VisualElement volumeRow = SettingRow();
            volumeRow.Add(SettingText("Music volume", "The same setting as Music in the game's Audio settings. Changing either one changes both."));
            settingsVolume = new VolumeControl(160f);
            volumeRow.Add(settingsVolume);
            scroll.Add(volumeRow);
            RenderVolumeSettings(scroll);
            bool dry = settings.DryAudio;
            scroll.Add(ToggleRow("Play music dry",
                "In the arena, play music straight to your headphones instead of through the arena's speakers. Works with My music and Server music.",
                dry, () => controller.SetDryAudio(!dry)));

            scroll.Add(SectionTitle("Mini player"));
            MiniPlayerMode mode = settings.MiniPlayer.Mode;
            scroll.Add(ChoiceRow("Now-playing card",
                "Drag it by the song name to move it anywhere, whenever the mouse is free (menus, pause menu, or with this window open). Its X hides it until the next song.",
                ("Pop up for each song", mode == MiniPlayerMode.PopUp, () => controller.SetMiniPlayerMode(MiniPlayerMode.PopUp)),
                ("Always on", mode == MiniPlayerMode.AlwaysOn, () => controller.SetMiniPlayerMode(MiniPlayerMode.AlwaysOn)),
                ("Off", mode == MiniPlayerMode.Off, () => controller.SetMiniPlayerMode(MiniPlayerMode.Off)),
                ("Reset position", false, controller.ResetMiniPlayerPosition)));
        }

        private void RenderHotkeySettings(VisualElement scroll)
        {
            scroll.Add(SectionTitle("Hotkeys"));
            HotkeySettings keys = controller.Settings.Hotkeys;
            scroll.Add(HotkeyRow("Open or close this window", keys, k => k.TogglePanel, (k, v) => k.TogglePanel = v));
            scroll.Add(HotkeyRow("Play / pause", keys, k => k.PlayPause, (k, v) => k.PlayPause = v));
            scroll.Add(HotkeyRow("Next song", keys, k => k.Next, (k, v) => k.Next = v));
            scroll.Add(HotkeyRow("Previous song", keys, k => k.Previous, (k, v) => k.Previous = v));
            scroll.Add(Note("Click a key, then press the new one. Escape cancels, Backspace clears it. Hotkeys don't fire while you type in chat."));
        }

        private static Label SectionTitle(string text)
        {
            Label title = Ui.Label(text, 16, bold: true);
            title.style.marginTop = 18;
            title.style.marginBottom = 8;
            return title;
        }

        private static Label Note(string text)
        {
            Label note = Ui.Label(text, 12, muted: true);
            note.style.whiteSpace = WhiteSpace.Normal;
            note.style.marginBottom = 8;
            return note;
        }

        private static VisualElement SettingRow()
        {
            VisualElement row = Ui.Row();
            Ui.SetPadding(row.style, 10f);
            row.style.marginBottom = 4;
            row.style.backgroundColor = Ui.Overlay(0.04f);
            Ui.SetRadius(row.style, 8f);
            return row;
        }

        private static VisualElement SettingText(string name, string description)
        {
            VisualElement text = Ui.Column();
            text.style.flexGrow = 1;
            text.style.flexShrink = 1;
            text.Add(Ui.Label(name, 14, bold: true));
            if (!string.IsNullOrEmpty(description))
            {
                Label detail = Ui.Label(description, 12, muted: true);
                detail.style.whiteSpace = WhiteSpace.Normal;
                text.Add(detail);
            }
            return text;
        }

        /// <summary>A setting with a few buttons, the selected one painted in the accent color.</summary>
        private static VisualElement ChoiceRow(string name, string description, params (string Label, bool Selected, Action OnClick)[] options)
        {
            VisualElement row = SettingRow();
            row.style.flexDirection = FlexDirection.Column;
            row.style.alignItems = Align.Stretch;
            row.Add(SettingText(name, description));
            VisualElement buttons = Ui.Row();
            buttons.style.flexWrap = Wrap.Wrap;
            buttons.style.marginTop = 8;
            foreach ((string label, bool selected, Action onClick) in options)
            {
                Button button = Ui.Button(label, onClick, selected, 12);
                button.style.marginBottom = 4;
                buttons.Add(button);
            }
            row.Add(buttons);
            return row;
        }

        /// <summary>An on/off setting with a switch on the right.</summary>
        private static VisualElement ToggleRow(string name, string description, bool on, Action toggle)
        {
            VisualElement row = SettingRow();
            row.Add(SettingText(name, description));
            row.Add(Ui.Switch(on));
            // The whole row is the click target, not just the switch.
            row.RegisterCallback<ClickEvent>(_ => Ui.Safe(toggle));
            return row;
        }

        // ---------------------------------------------------------------- Hotkeys

        private VisualElement HotkeyRow(string name, HotkeySettings keys, Func<HotkeySettings, string> get, Action<HotkeySettings, string> set)
        {
            VisualElement row = SettingRow();
            row.Add(SettingText(name, null));
            bool capturing = rebindGetter == get;
            string key = get(keys);
            string text = capturing ? "Press a key..." : string.IsNullOrEmpty(key) ? "Not set" : key.ToUpperInvariant();
            Button button = Ui.Button(text, () =>
            {
                rebindGetter = get;
                rebindSetter = set;
                MarkDirty();
            }, capturing, 12);
            button.style.width = 140;
            row.Add(button);
            return row;
        }

        private void EndRebind()
        {
            if (rebindSetter != null)
            {
                rebindEndedFrame = Time.frameCount;
            }
            rebindGetter = null;
            rebindSetter = null;
            MarkDirty();
        }

        private void PollRebind()
        {
            Keyboard keyboard = Keyboard.current;
            if (rebindSetter == null || keyboard == null)
            {
                return;
            }
            foreach (KeyControl control in keyboard.allKeys)
            {
                if (control == null || !control.wasPressedThisFrame)
                {
                    continue;
                }
                if (control.keyCode == Key.Escape)
                {
                    EndRebind();
                    return;
                }
                string value = control.keyCode == Key.Backspace || control.keyCode == Key.Delete ? string.Empty : control.keyCode.ToString();
                rebindSetter(controller.Settings.Hotkeys, value);
                controller.SaveSoon();
                EndRebind();
                return;
            }
        }
    }
}
