using System;
using PuckMusicPlayer.Player.Core;
using PuckMusicPlayer.Player.Game;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// A small now-playing card with transport buttons. It replaces the game's own now-playing popup
    /// (hidden by a patch). It can pop up for each song, stay on, or be off, and can be dragged anywhere
    /// whenever the mouse is free (menus, pause menu, or with the player panel open).
    /// </summary>
    internal class MiniPlayer : UIView
    {
        private const float CardWidth = 360f;

        private MusicController controller;
        private PlayerPanel panel;

        private VisualElement overlay;
        private VisualElement card;
        private VisualElement cover;
        private Label titleLabel;
        private Label artistLabel;
        private VisualElement progressTrack;
        private VisualElement progressFill;
        private Label timeLabel;
        private VisualElement controls;
        private Button linkButton;

        private float visibleUntil;
        private bool isPointerOver;
        private bool isDragging;
        private int dragPointerId;
        private Vector2 dragStartPointer;
        private Vector2 dragStartPosition;

        private Song shownSong;
        private bool shownPlaying;

        protected override bool ShouldBeVisible
        {
            get
            {
                if (controller == null)
                {
                    return false;
                }
                switch (controller.Settings.MiniPlayer.Mode)
                {
                    case MiniPlayerMode.AlwaysOn:
                        return true;
                    case MiniPlayerMode.PopUp:
                        // The pointer only counts while the mouse is free; a locked cursor sends no leave event.
                        bool hovered = isPointerOver && GlobalStateManager.UIState.IsMouseRequired;
                        return isDragging || hovered || (panel != null && panel.IsOpen)
                            || (Time.realtimeSinceStartup < visibleUntil && SettingsManager.MusicVolume > 0f);
                    default:
                        return false;
                }
            }
        }

        public static MiniPlayer Create(GameObject host, MusicController controller, PlayerPanel panel)
        {
            MiniPlayer mini = host.AddComponent<MiniPlayer>();
            mini.controller = controller;
            mini.panel = panel;
            mini.InputCapture = UIInputCapture.None;
            controller.Changed += mini.OnControllerChanged;
            UIManager.RegisterView(mini);
            mini.PopUp();
            return mini;
        }

        public override void OnDestroy()
        {
            if (controller != null)
            {
                controller.Changed -= OnControllerChanged;
            }
            UIManager.UnregisterView(this);
            base.OnDestroy();
        }

        /// <summary>Shows the card for a few seconds in pop-up mode.</summary>
        public void PopUp()
        {
            if (controller != null)
            {
                visibleUntil = Time.realtimeSinceStartup + controller.Settings.MiniPlayer.PopUpSeconds;
            }
        }

        protected override void HandleHidden()
        {
            isPointerOver = false;
        }

        // ---------------------------------------------------------------- Building

        protected override VisualElement ResolveView(VisualElement root)
        {
            View?.RemoveFromHierarchy();

            overlay = new VisualElement { name = "PuckMusicPlayerMiniView" };
            overlay.style.position = Position.Absolute;
            overlay.style.left = 0;
            overlay.style.right = 0;
            overlay.style.top = 0;
            overlay.style.bottom = 0;
            overlay.pickingMode = PickingMode.Ignore;
            overlay.RegisterCallback<GeometryChangedEvent>(_ => ApplyPosition());

            card = Ui.Column();
            card.style.position = Position.Absolute;
            card.style.width = CardWidth;
            card.style.backgroundColor = Ui.WindowColor;
            Ui.SetRadius(card.style, 10f);
            Ui.SetBorder(card.style, 1f, new Color(1f, 1f, 1f, 0.12f));
            Ui.SetPadding(card.style, 10f);
            card.RegisterCallback<PointerEnterEvent>(_ => isPointerOver = true);
            card.RegisterCallback<PointerLeaveEvent>(_ =>
            {
                isPointerOver = false;
                PopUp();
            });
            overlay.Add(card);

            // The top row is the drag handle: cover and song details.
            VisualElement top = Ui.Row();
            top.RegisterCallback<PointerDownEvent>(OnDragStart);
            top.RegisterCallback<PointerMoveEvent>(OnDragMove);
            top.RegisterCallback<PointerUpEvent>(OnDragEnd);
            top.RegisterCallback<PointerCaptureOutEvent>(_ => EndDrag());
            cover = new VisualElement();
            cover.style.width = 52;
            cover.style.height = 52;
            cover.style.flexShrink = 0;
            cover.style.backgroundColor = Ui.SurfaceColor;
            cover.style.backgroundSize = new BackgroundSize(BackgroundSizeType.Cover);
            Ui.SetRadius(cover.style, 6f);
            cover.pickingMode = PickingMode.Ignore;
            top.Add(cover);
            VisualElement details = Ui.Column();
            details.style.flexGrow = 1;
            details.style.flexShrink = 1;
            details.style.marginLeft = 10;
            details.style.overflow = Overflow.Hidden;
            details.pickingMode = PickingMode.Ignore;
            titleLabel = Ui.Label(string.Empty, 15, bold: true);
            artistLabel = Ui.Label(string.Empty, 12, muted: true);
            details.Add(titleLabel);
            details.Add(artistLabel);
            top.Add(details);
            linkButton = Ui.Button("SPOTIFY", OpenLink, size: 10);
            linkButton.style.marginRight = 0;
            top.Add(linkButton);
            card.Add(top);

            VisualElement progressRow = Ui.Row();
            progressRow.style.marginTop = 8;
            progressTrack = new VisualElement();
            progressTrack.style.flexGrow = 1;
            progressTrack.style.height = 6;
            progressTrack.style.backgroundColor = Ui.TrackColor;
            Ui.SetRadius(progressTrack.style, 3f);
            progressTrack.RegisterCallback<PointerDownEvent>(OnProgressPointerDown);
            progressFill = new VisualElement();
            progressFill.style.height = Length.Percent(100);
            progressFill.style.backgroundColor = Ui.AccentColor;
            Ui.SetRadius(progressFill.style, 3f);
            progressFill.pickingMode = PickingMode.Ignore;
            progressTrack.Add(progressFill);
            progressRow.Add(progressTrack);
            timeLabel = Ui.Label(string.Empty, 11, muted: true);
            timeLabel.style.marginLeft = 8;
            timeLabel.style.width = 76;
            timeLabel.style.unityTextAlign = TextAnchor.MiddleRight;
            progressRow.Add(timeLabel);
            card.Add(progressRow);

            controls = Ui.Row();
            controls.style.marginTop = 8;
            controls.style.justifyContent = Justify.Center;
            card.Add(controls);

            root.Add(overlay);
            return overlay;
        }

        protected override void Render()
        {
            if (controls == null)
            {
                return;
            }
            controls.Clear();
            bool canControl = controller.CanControl;
            PlayerSettings settings = controller.Settings;

            Button shuffle = Small("SHUFFLE", () => controller.SetShuffle(!settings.Shuffle), settings.Shuffle);
            Button previous = Small("PREV", controller.Previous);
            Button play = Small(controller.IsPlaying ? "PAUSE" : "PLAY", controller.TogglePlayPause, true);
            play.style.width = 70;
            Button next = Small("NEXT", controller.Next);
            LoopMode loop = settings.Loop;
            Button loopButton = Small(loop == LoopMode.One ? "LOOP 1" : "LOOP", controller.CycleLoop, loop != LoopMode.Off);
            foreach (Button button in new[] { shuffle, previous, play, next, loopButton })
            {
                button.SetEnabled(canControl);
                controls.Add(button);
            }
            Button add = Small("ADD SONGS", () => panel?.OpenImportFolderFromButton());
            add.style.marginLeft = 6;
            controls.Add(add);
            Button open = Small("MENU", () => panel?.Toggle());
            open.style.marginRight = 0;
            controls.Add(open);
            RenderSong();
            ApplyPosition();
        }

        private static Button Small(string text, Action onClick, bool selected = false)
        {
            Button button = Ui.Button(text, onClick, selected, 10);
            button.style.paddingLeft = 7;
            button.style.paddingRight = 7;
            button.style.marginRight = 4;
            return button;
        }

        // ---------------------------------------------------------------- Live parts

        private void Update()
        {
            if (controller == null)
            {
                return;
            }
            // Pop up on a new song, and when the music is paused or resumed.
            Song song = controller.NowPlaying;
            bool playing = controller.IsPlaying;
            if (song != shownSong || playing != shownPlaying)
            {
                if (song != null)
                {
                    PopUp();
                }
                shownSong = song;
                shownPlaying = playing;
                MarkDirty();
            }
            if (IsVisible && card != null)
            {
                RenderSong();
            }
        }

        private void RenderSong()
        {
            Song song = controller.NowPlaying;
            titleLabel.text = song != null ? song.Name : "Nothing playing";
            artistLabel.text = song != null ? song.Artist : controller.SilenceReason ?? string.Empty;
            cover.style.backgroundImage = song?.CoverTexture != null ? new StyleBackground(song.CoverTexture) : new StyleBackground(StyleKeyword.None);
            string link = song?.Link;
            linkButton.style.display = string.IsNullOrEmpty(link) ? DisplayStyle.None : DisplayStyle.Flex;
            linkButton.text = link != null && link.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0 ? "SPOTIFY"
                : link != null && link.IndexOf("soundcloud", StringComparison.OrdinalIgnoreCase) >= 0 ? "SOUNDCLOUD" : "LINK";
            float length = controller.Length;
            float position = Mathf.Min(controller.Position, length);
            progressFill.style.width = Length.Percent(length > 0f ? 100f * position / length : 0f);
            timeLabel.text = song != null ? Ui.FormatTime(position) + " / " + Ui.FormatTime(length) : string.Empty;
        }

        private void OpenLink()
        {
            string link = controller.NowPlaying?.Link;
            if (!string.IsNullOrEmpty(link))
            {
                EventManager.Trigger(new ExternalLinkOpenRequested(link));
            }
        }

        private void OnProgressPointerDown(PointerDownEvent e)
        {
            float width = progressTrack.layout.width;
            if (width > 0f && controller.Length > 0f)
            {
                controller.Seek(controller.Length * Mathf.Clamp01(e.localPosition.x / width));
            }
        }

        private void OnControllerChanged()
        {
            MarkDirty();
        }

        // ---------------------------------------------------------------- Dragging

        /// <summary>The space the card can move in, in panel pixels.</summary>
        private Vector2 FreeSpace()
        {
            Rect area = overlay.layout;
            Rect size = card.layout;
            return new Vector2(Mathf.Max(area.width - size.width, 0f), Mathf.Max(area.height - size.height, 0f));
        }

        /// <summary>Places the card from the saved position, which is a fraction of the screen so it survives resolution changes.</summary>
        private void ApplyPosition()
        {
            if (card == null || overlay == null || isDragging || float.IsNaN(overlay.layout.width))
            {
                return;
            }
            Vector2 free = FreeSpace();
            MiniPlayerSettings settings = controller.Settings.MiniPlayer;
            card.style.left = Mathf.Round(free.x * settings.X);
            card.style.top = Mathf.Round(free.y * settings.Y);
        }

        private void OnDragStart(PointerDownEvent e)
        {
            if (e.button != 0 || isDragging)
            {
                return;
            }
            isDragging = true;
            dragPointerId = e.pointerId;
            dragStartPointer = e.position;
            dragStartPosition = new Vector2(card.layout.x, card.layout.y);
            ((VisualElement)e.currentTarget).CapturePointer(e.pointerId);
            e.StopPropagation();
        }

        private void OnDragMove(PointerMoveEvent e)
        {
            if (!isDragging || e.pointerId != dragPointerId)
            {
                return;
            }
            Vector2 free = FreeSpace();
            Vector2 delta = (Vector2)e.position - dragStartPointer;
            card.style.left = Mathf.Clamp(dragStartPosition.x + delta.x, 0f, free.x);
            card.style.top = Mathf.Clamp(dragStartPosition.y + delta.y, 0f, free.y);
        }

        private void OnDragEnd(PointerUpEvent e)
        {
            if (!isDragging || e.pointerId != dragPointerId)
            {
                return;
            }
            ((VisualElement)e.currentTarget).ReleasePointer(e.pointerId);
            EndDrag();
        }

        private void EndDrag()
        {
            if (!isDragging)
            {
                return;
            }
            isDragging = false;
            Vector2 free = FreeSpace();
            MiniPlayerSettings settings = controller.Settings.MiniPlayer;
            settings.X = free.x > 0f ? Mathf.Clamp01(card.resolvedStyle.left / free.x) : MiniPlayerSettings.DefaultX;
            settings.Y = free.y > 0f ? Mathf.Clamp01(card.resolvedStyle.top / free.y) : MiniPlayerSettings.DefaultY;
            controller.SaveSoon();
        }
    }
}
