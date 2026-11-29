using BranteAccess.Core.Updates;
using BranteAccess.Module.Screens;
using UnityEngine;

namespace BranteAccess.Module
{
    /// <summary>
    /// Speaks the launch update check's result: once per process, queued, only while the main
    /// menu itself is focused and has been for <see cref="SettleSeconds"/>, so the menu's own
    /// arrival lines (screen name, first button) are already queued ahead of it and nothing in
    /// the startup flow (disclaimer, intro cutscene, name entry) is talked over. A result that
    /// arrives later while the player sits at the menu speaks then; one that arrives after the
    /// player left waits for the next visit. Silence when no newer release exists or the check
    /// failed (the host logged why).
    /// </summary>
    internal static class UpdateNotice
    {
        private const float SettleSeconds = 1.5f;

        // When the main menu last became the focused screen; negative while it is not.
        private static float _menuSince = -1f;

        public static void Tick()
        {
            if (!(ScreenManager.Current is MainMenuScreen))
            {
                _menuSince = -1f;
                return;
            }
            float now = Time.unscaledTime;
            if (_menuSince < 0f) _menuSince = now;
            if (now - _menuSince < SettleSeconds) return;

            string newer = UpdateCheck.TakeUpdate();
            if (newer == null) return;
            Mod.Log("Update check: announcing " + newer + " at the main menu");
            Mod.Speech.Output(Loc.T("update.available"));
        }
    }
}
