using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UIElements;

namespace PuckMusicPlayer.Player.UI
{
    /// <summary>
    /// A "Music" button under "Settings" in Puck's main menu and pause (Esc) menu, that opens the player.
    /// It copies the Settings button's style classes, so it looks like the game's own buttons.
    /// </summary>
    internal static class MenuButtons
    {
        private const string ButtonName = "PuckMusicPlayerMenuButton";

        private static readonly List<Button> added = new List<Button>();

        public static PlayerPanel Panel { get; set; }

        /// <summary>Adds the button to menus already built, for when the mod starts after the game's UI.</summary>
        public static void AddToExistingMenus()
        {
            foreach (UIView view in UnityEngine.Object.FindObjectsByType<UIView>())
            {
                if (view is UIMainMenu || view is UIPauseMenu)
                {
                    AddTo(view.View);
                }
            }
        }

        public static void RemoveAll()
        {
            foreach (Button button in added)
            {
                button?.RemoveFromHierarchy();
            }
            added.Clear();
            Panel = null;
        }

        private static void AddTo(VisualElement view)
        {
            try
            {
                Button settings = view?.Q<Button>("SettingsButton");
                VisualElement parent = settings?.parent;
                if (parent == null || view.Q<Button>(ButtonName) != null)
                {
                    return;
                }
                Button music = new Button(Open) { name = ButtonName };
                foreach (string className in ClassesOf(settings))
                {
                    addClass?.Invoke(music, new object[] { className });
                }
                // Match the game's lettering: its menu buttons are in capitals.
                string text = settings.text ?? string.Empty;
                music.text = text.Length > 0 && text == text.ToUpperInvariant() ? "MUSIC" : "Music";
                parent.Insert(parent.IndexOf(settings) + 1, music);
                added.RemoveAll(b => b == null || b.panel == null);
                added.Add(music);
            }
            catch (Exception e)
            {
                Plugin.Log.Warning("Could not add the Music button to a menu: " + e.Message);
            }
        }

        // GetClasses and AddToClassList are looked up at run time: their signatures drag in netstandard 2.1, which
        // this net4.8 build can't reference directly (the same reason Thumbnails looks up LoadImage).
        private static readonly System.Reflection.MethodInfo getClasses = AccessTools.Method(typeof(VisualElement), "GetClasses");
        private static readonly System.Reflection.MethodInfo addClass = AccessTools.Method(typeof(VisualElement), "AddToClassList", new[] { typeof(string) });

        private static IEnumerable<string> ClassesOf(VisualElement element)
        {
            return getClasses?.Invoke(element, null) as IEnumerable<string> ?? Array.Empty<string>();
        }

        private static void Open()
        {
            Ui.Safe(() =>
            {
                if (Panel != null && !Panel.IsOpen)
                {
                    Panel.Toggle();
                }
            });
        }

        [HarmonyPatch(typeof(UIMainMenu), "Initialize")]
        private static class MainMenuInitialize
        {
            private static void Postfix(UIMainMenu __instance)
            {
                if (Panel != null)
                {
                    AddTo(__instance.View);
                }
            }
        }

        [HarmonyPatch(typeof(UIPauseMenu), "Initialize")]
        private static class PauseMenuInitialize
        {
            private static void Postfix(UIPauseMenu __instance)
            {
                if (Panel != null)
                {
                    AddTo(__instance.View);
                }
            }
        }
    }
}
