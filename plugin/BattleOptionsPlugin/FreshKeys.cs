using System;
using System.Collections.Generic;
using PrKit;
using MenuKey = Il2CppSystem.Input.Key;

namespace BattleOptions
{
    // The keys of a window that one press opens from a game screen's hook and that then reads its own keys in the
    // plugin's Update. A gamepad button counts as "down" from one InputSystemManager.Update to the next, not for one
    // Time.frameCount: the game's screens read it after that update, and the plugin's Update can come before it. So the
    // press that opened the window was read again on the next frame and closed it at once (Missables, Deck 2026-12-26).
    // A key that is down when the window opens or closes counts again only once it has been let go.
    sealed class FreshKeys
    {
        readonly List<MenuKey> spent = new List<MenuKey>();

        // the window has just opened or closed
        public void Spend()
        {
            spent.Clear();
            foreach (var key in MenuKey.AllKeyData)
                if (MenuKeys.Held(key)) spent.Add(key);
        }

        // once a frame, before Pressed, whether the window is open or not
        public void Update()
        {
            if (spent.Count > 0) spent.RemoveAll(key => !MenuKeys.Held(key));
        }

        public bool Pressed(MenuKey key) => !IsSpent(key) && MenuKeys.Pressed(key);

        public bool Held(MenuKey key) => !IsSpent(key) && MenuKeys.Held(key);

        bool IsSpent(MenuKey key) => key != null && spent.Exists(s => s.Pointer == key.Pointer);
    }
}
