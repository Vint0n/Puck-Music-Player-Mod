using System;
using System.Linq;
using PuckMusicPlayer.Player.Audio;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// The "Volume controls" part of Settings, like Spotify's: volume normalisation and the
    /// equalizer. (No Quiet/Normal/Loud level: the volume slider already does that job.) Owned by the sound code; PlayerPanel.Settings.cs calls
    /// <see cref="RenderVolumeSettings"/>.
    /// </summary>
    internal partial class PlayerPanel
    {
        private bool presetListOpen;
        private bool savingPreset;
        private string presetNameDraft;
        private int drawnSoundVersion = -1;

        partial void RenderVolumeSettings(VisualElement container)
        {
            SoundSettings sound = SoundSystem.Settings;

            container.Add(SectionTitle("Volume controls"));

            bool normalize = sound.Normalize;
            VisualElement normalizeRow = ToggleRow("Volume normalisation",
                "Play every song at the same loudness, so a quiet song and a loud one sound alike at the same volume.", normalize, () =>
                {
                    sound.Normalize = !normalize;
                    SoundSystem.SettingsChanged();
                    MarkDirty();
                });
            container.Add(normalizeRow);
            string status = NormalisationStatus(sound);
            if (status != null)
            {
                Label note = Ui.Label(status, 11, muted: true);
                note.style.marginLeft = 10;
                note.style.marginTop = -2;
                note.style.marginBottom = 6;
                note.style.whiteSpace = WhiteSpace.Normal;
                container.Add(note);
            }

            bool equalizer = sound.EqualizerOn;
            container.Add(ToggleRow("Equalizer", "Shape the sound: drag a dot up for more of that range, down for less.", equalizer, () =>
            {
                sound.EqualizerOn = !equalizer;
                SoundSystem.SettingsChanged();
                MarkDirty();
            }));
            if (equalizer)
            {
                container.Add(EqualizerPanel(sound));
            }

            // Redraw the measuring note as songs get measured, while Settings is showing
            // (but not mid-drag or while typing a preset name, which a redraw would interrupt).
            drawnSoundVersion = SoundSystem.Version;
            container.schedule.Execute(() =>
            {
                bool eqRunning = SoundSystem.Settings.EqualizerOn && SoundSystem.ActiveSourceCount > 0;
                bool eqChanged = SoundSystem.Settings.EqualizerOn && eqRunning != drawnEqRunning;
                if ((SoundSystem.Version != drawnSoundVersion || eqChanged) && !dragInProgress && !savingPreset)
                {
                    drawnSoundVersion = SoundSystem.Version;
                    MarkDirty();
                }
            }).Every(1000);
        }

        private bool dragInProgress;
        private bool drawnEqRunning;

        private static string NormalisationStatus(SoundSettings sound)
        {
            if (!sound.Normalize) return null;
            int queued = SoundSystem.QueuedCount + (SoundSystem.Measuring != null ? 1 : 0);
            if (queued > 0)
            {
                return "Measuring how loud your songs are: " + queued + " to go. Songs play at their own level until they're measured.";
            }
            if (SoundSystem.CurrentGainDb is double gain)
            {
                return "This song: " + (gain >= 0 ? "+" : "") + gain.ToString("0.0") + " dB.";
            }
            return null;
        }

        private VisualElement EqualizerPanel(SoundSettings sound)
        {
            VisualElement panel = Ui.Column();
            Ui.SetPadding(panel.style, 12f);
            panel.style.marginBottom = 8;
            panel.style.backgroundColor = new Color(1f, 1f, 1f, 0.06f);
            Ui.SetRadius(panel.style, 8f);

            // Presets, Save preset ... Reset
            VisualElement bar = Ui.Row();
            bar.style.alignItems = Align.Center;
            bar.Add(Ui.Label("Presets", 13, muted: true));
            Button presetButton = Ui.Button(sound.CurrentPresetName() + "  \u25BE", () =>
            {
                presetListOpen = !presetListOpen;
                savingPreset = false;
                MarkDirty();
            }, presetListOpen, 12);
            presetButton.style.marginLeft = 10;
            presetButton.style.minWidth = 140;
            presetButton.tooltip = "Choose a preset";
            bar.Add(presetButton);
            Button save = Ui.Button("Save preset", () =>
            {
                savingPreset = !savingPreset;
                presetListOpen = false;
                presetNameDraft = sound.NextPresetName();
                MarkDirty();
            }, savingPreset, 12);
            save.tooltip = "Save these settings as a preset of your own";
            bar.Add(save);
            VisualElement spacer = Ui.Spacer();
            bar.Add(spacer);
            Button reset = Ui.Button("Reset", () =>
            {
                sound.ResetBands();
                SoundSystem.SettingsChanged();
                MarkDirty();
            }, size: 12);
            reset.tooltip = "Set every band back to 0 dB";
            reset.SetEnabled(sound.Bands.Any(b => Math.Abs(b) > 0.01f));
            bar.Add(reset);
            panel.Add(bar);

            if (presetListOpen) panel.Add(PresetList(sound));
            if (savingPreset) panel.Add(SavePresetRow(sound));

            bool running = SoundSystem.ActiveSourceCount > 0;
            Label state = Ui.Label(running
                ? "\u25CF Shaping the music now"
                : "\u25CB Starts when music plays", 11, muted: !running);
            if (running) state.style.color = Ui.AccentColor;
            state.style.marginTop = 6;
            state.tooltip = running
                ? "The equalizer is running on the music, in the arena speakers and dry alike."
                : "Nothing is playing yet, or the music hasn't reached the equalizer. If music plays and this stays grey, check Puck/Logs/Puck.log for \"PuckMusicPlayer\" lines.";
            panel.Add(state);
            drawnEqRunning = running;

            panel.Add(new EqualizerView(
                () => SoundSystem.Settings.Bands,
                (band, gain) =>
                {
                    dragInProgress = true;
                    SoundSystem.Settings.SetBand(band, gain);
                    SoundSystem.Preview();
                },
                () =>
                {
                    dragInProgress = false;
                    SoundSystem.SettingsChanged();
                    MarkDirty(); // the preset name may have changed to Manual
                }));
            return panel;
        }

        private VisualElement PresetList(SoundSettings sound)
        {
            VisualElement list = Ui.Row();
            list.style.flexWrap = Wrap.Wrap;
            list.style.marginTop = 8;
            string current = sound.CurrentPresetName();
            foreach (EqPreset preset in sound.AllPresets().ToList())
            {
                EqPreset chosen = preset;
                bool custom = !SoundSettings.IsBuiltIn(preset.Name);
                Button button = Ui.Button(preset.Name, () =>
                {
                    sound.ApplyPreset(chosen);
                    presetListOpen = false;
                    SoundSystem.SettingsChanged();
                    MarkDirty();
                }, preset.Name == current, 12);
                button.style.marginBottom = 4;
                list.Add(button);
                if (custom)
                {
                    Button delete = ConfirmButton("eq-delete:" + preset.Name, "\u00D7", "Delete " + preset.Name + "?", () =>
                    {
                        sound.DeletePreset(chosen.Name);
                        SoundSystem.SettingsChanged();
                    });
                    delete.tooltip = "Delete this preset";
                    delete.style.marginLeft = -6;
                    delete.style.marginBottom = 4;
                    list.Add(delete);
                }
            }
            return list;
        }

        private VisualElement SavePresetRow(SoundSettings sound)
        {
            VisualElement row = Ui.Row();
            row.style.alignItems = Align.Center;
            row.style.marginTop = 8;
            TextField name = Ui.TextField("Preset name");
            name.value = presetNameDraft ?? sound.NextPresetName();
            name.maxLength = 32;
            name.style.flexGrow = 1;
            name.style.marginRight = 6;
            name.RegisterValueChangedCallback(e => presetNameDraft = e.newValue);
            Action commit = () =>
            {
                sound.SavePreset(name.value);
                savingPreset = false;
                presetNameDraft = null;
                SoundSystem.SettingsChanged();
                MarkDirty();
            };
            name.RegisterCallback<KeyDownEvent>(e =>
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) Ui.Safe(commit);
                else if (e.keyCode == KeyCode.Escape)
                {
                    savingPreset = false;
                    MarkDirty();
                }
            });
            row.Add(name);
            row.Add(Ui.Button("Save", commit, selected: true, size: 12));
            row.Add(Ui.Button("Cancel", () =>
            {
                savingPreset = false;
                MarkDirty();
            }, size: 12));
            return row;
        }
    }
}
