using PuckMusicPlayer.Player.Game;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// A speaker button (mute) and a volume slider, like Spotify's. It shows and sets the game's Music volume,
    /// so it stays in step with the game's Audio settings. Call <see cref="Refresh"/> each frame it is shown.
    /// </summary>
    internal class VolumeControl : VisualElement
    {
        private readonly Button muteButton;
        private readonly Icons.IconElement icon;
        private readonly VisualElement hit;
        private readonly VisualElement fill;
        private readonly VisualElement knob;
        private bool dragging;
        private float shown = -1f;

        public VolumeControl(float width = 100f)
        {
            style.flexDirection = FlexDirection.Row;
            style.alignItems = Align.Center;
            style.flexShrink = 0;

            muteButton = Icons.Button(IconKind.Volume, () =>
            {
                GameVolume.ToggleMute();
                Refresh();
            }, "Mute", 30);
            icon = muteButton.Q<Icons.IconElement>();
            Add(muteButton);

            // A taller invisible hit area around the thin visible track, like the progress bar.
            hit = new VisualElement();
            hit.style.width = width;
            hit.style.height = 16;
            hit.style.marginLeft = 4;
            hit.style.justifyContent = Justify.Center;
            VisualElement track = new VisualElement { pickingMode = PickingMode.Ignore };
            track.style.height = 4;
            track.style.backgroundColor = Ui.TrackColor;
            Ui.SetRadius(track.style, 2f);
            fill = new VisualElement { pickingMode = PickingMode.Ignore };
            fill.style.height = Length.Percent(100);
            fill.style.backgroundColor = Ui.TextColor;
            Ui.SetRadius(fill.style, 2f);
            track.Add(fill);
            knob = new VisualElement { pickingMode = PickingMode.Ignore };
            knob.style.position = Position.Absolute;
            knob.style.width = 12;
            knob.style.height = 12;
            knob.style.top = -4;
            knob.style.marginLeft = -6;
            knob.style.backgroundColor = Color.white;
            Ui.SetRadius(knob.style, 6f);
            knob.style.display = DisplayStyle.None;
            track.Add(knob);
            hit.Add(track);
            Add(hit);

            hit.RegisterCallback<PointerEnterEvent>(_ => ShowHover(true));
            hit.RegisterCallback<PointerLeaveEvent>(_ => ShowHover(false));
            hit.RegisterCallback<PointerDownEvent>(e =>
            {
                dragging = true;
                hit.CapturePointer(e.pointerId);
                SetFrom(e.localPosition.x);
                e.StopPropagation();
            });
            hit.RegisterCallback<PointerMoveEvent>(e =>
            {
                if (dragging && hit.HasPointerCapture(e.pointerId))
                {
                    SetFrom(e.localPosition.x);
                }
            });
            hit.RegisterCallback<PointerUpEvent>(e => EndDrag(e.pointerId));
            hit.RegisterCallback<PointerCaptureOutEvent>(_ =>
            {
                dragging = false;
                ShowHover(false);
            });
            Refresh();
        }

        /// <summary>Shows the current volume, so a change made in the game's settings shows here too.</summary>
        public void Refresh()
        {
            float value;
            try
            {
                value = GameVolume.Value;
            }
            catch (System.Exception)
            {
                return; // The game's settings aren't loaded yet.
            }
            if (Mathf.Approximately(value, shown))
            {
                return;
            }
            shown = value;
            fill.style.width = Length.Percent(value * 100f);
            knob.style.left = Length.Percent(value * 100f);
            icon.Kind = value <= 0.001f ? IconKind.VolumeMute : value < 0.5f ? IconKind.VolumeLow : IconKind.Volume;
            muteButton.tooltip = value <= 0.001f ? "Unmute" : "Mute  ·  volume " + Mathf.RoundToInt(value * 100f) + "%";
        }

        private void SetFrom(float x)
        {
            float width = hit.layout.width;
            if (width <= 0f)
            {
                return;
            }
            Ui.Safe(() => GameVolume.Set(Mathf.Clamp01(x / width)));
            Refresh();
        }

        private void EndDrag(int pointerId)
        {
            if (hit.HasPointerCapture(pointerId))
            {
                hit.ReleasePointer(pointerId);
            }
            dragging = false;
        }

        private void ShowHover(bool on)
        {
            bool show = on || dragging;
            knob.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            fill.style.backgroundColor = show ? Ui.AccentColor : Ui.TextColor;
        }
    }
}
