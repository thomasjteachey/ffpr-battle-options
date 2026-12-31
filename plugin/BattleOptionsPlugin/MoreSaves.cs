using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using Il2CppSystems.Files;
using Last.Management;
using Last.UI.KeyInput;
using PrKit;
using UnityEngine;
using UnityEngine.UI;
using Cursor = Last.UI.Cursor;
using MenuKey = Il2CppSystem.Input.Key;
using Object = UnityEngine.Object;

namespace BattleOptions
{
    // More Save Files (FF I to VI): 100 files instead of 20, and the last three autosaves instead of one.
    //
    // The game's slots are 1 to 20 (files), 21 (autosave) and 22 (quick save). Ours come after them: 23 to 102 are
    // File 21 to File 100, 103 and 104 the two autosaves before the newest. The new files join the game's own list
    // (SaveSlotDataList), so it saves to them, loads them and finds the latest among them by itself; what it has built in is
    // the 22 slots it reads at the start.
    //
    // The Save and Load lists show them in pages of 20 files. The game's own page buttons turn the page, and so does going
    // past the last or the first row; the button bar says which page it is. The autosaves and the quick save are on the
    // Load list's first page.
    //
    // Autosaves: the newest is always the game's slot 21, which a game over and the title know. Just before the game writes
    // it, what it held moves to 103, and 103's to 104. Those two are in the Load list only.
    //
    // Where: a folder of their own beside the saves ("Extra Files/<mod tag, or Game>/", or the list's own folder for a mod
    // with one save list per seed). Steam Cloud syncs only the save folder itself, at most 100 files for all mods together:
    // 82 more there would stop it syncing the player's normal saves. So these files stay on the machine that made them.
    //
    // Always on, with no Config row (the user, 2026-12-30).
    sealed class MoreSaves : Feature
    {
        const int GameFiles = 20, Added = 80;
        const int FirstAdded = 23, LastAdded = FirstAdded + Added - 1;   // File 21 to File 100
        internal const int Autosave2 = LastAdded + 1, Autosave3 = LastAdded + 2;
        const string AddedFolder = "Extra Files";
        static readonly Regex SlotName = new Regex(@"^slot(\d+)\.sav$", RegexOptions.Compiled);

        internal static bool On => hooked;   // false only when a hook is missing or the slots could not be added
        internal static int FileCount => On ? GameFiles + Added : GameFiles;
        // the number the player sees, from the slot's id, and back
        internal static int FileNumber(int slot) => slot >= FirstAdded && slot <= LastAdded ? slot - FirstAdded + GameFiles + 1 : slot;
        internal static int SlotOf(int number) => number > GameFiles ? number - GameFiles - 1 + FirstAdded : number;
        internal static bool IsFile(int slot) => slot >= 1 && slot <= GameFiles || On && slot >= FirstAdded && slot <= LastAdded;
        static bool IsOurs(int slot) => slot >= FirstAdded && slot <= Autosave3;

        static bool hooked;
        static readonly SaveSlotData[] older = new SaveSlotData[2];   // Autosave2, Autosave3
        static readonly HashSet<int> reading = new HashSet<int>();
        static int generation;
        const int Pages = (GameFiles + Added) / GameFiles;
        static SaveListController scrolled;   // its rows weren't laid out yet when it opened

        internal static IEnumerable<SaveSlotData> OlderAutosaves => On ? older.Where(a => a != null) : Enumerable.Empty<SaveSlotData>();

        // whether SaveSlotDataList and OlderAutosaves hold every save there is (New Game+ clears what no save names)
        internal static bool AllListed
        {
            get
            {
                if (On) return reading.Count == 0;
                for (int slot = FirstAdded; slot <= Autosave3; slot++) if (File.Exists(SaveFiles.PathOf(slot))) return false;
                return true;
            }
        }

        public override void Apply(Harmony harmony)
        {
            var list = typeof(SaveListController);
            var manager = typeof(SaveSlotManager);
            // the names first: without them a new slot would be written among the normal saves
            hooked = Hooks.Patch(harmony, AccessTools.Method(typeof(FileOperationUtility), "ConvertSha256"), typeof(MoreSaves), prefix: nameof(FileName))
                && Hooks.Patch(harmony, AccessTools.Method(manager, "Save", new[] { typeof(int), typeof(Il2CppSystem.Action<bool>), typeof(bool) }),
                    typeof(MoreSaves), prefix: nameof(Saving), postfix: nameof(Saved))
                && Hooks.Patch(harmony, list, "SetContentData", typeof(MoreSaves), prefix: nameof(Showing), postfix: nameof(Shown))
                && Hooks.Patch(harmony, list, "CreateDataList", typeof(MoreSaves), postfix: nameof(Listed))
                && Hooks.Patch(harmony, list, "UpdateView", typeof(MoreSaves), postfix: nameof(Filled))
                && Hooks.Patch(harmony, list, "SetActive", typeof(MoreSaves), postfix: nameof(Opened))
                && Hooks.Patch(harmony, list, "ResetCursor", typeof(MoreSaves), postfix: nameof(CursorReset))
                && Hooks.Patch(harmony, list, "SetLatestTimestampIndex", typeof(MoreSaves), prefix: nameof(ToLatest))
                && Hooks.Patch(harmony, typeof(Cursor), "NextIndex", typeof(MoreSaves), prefix: nameof(Next))
                && Hooks.Patch(harmony, typeof(Cursor), "PrevIndex", typeof(MoreSaves), prefix: nameof(Back))
                && Hooks.Patch(harmony, typeof(Cursor), "SkipNextIndex", typeof(MoreSaves), prefix: nameof(NextPage))
                && Hooks.Patch(harmony, typeof(Cursor), "SkipPrevIndex", typeof(MoreSaves), prefix: nameof(PreviousPage))
                && Hooks.Patch(harmony, typeof(SavePopup), "SetDataName", typeof(MoreSaves), prefix: nameof(Naming), postfix: nameof(PopupNamed))
                && Hooks.Patch(harmony, typeof(GameOverLoadPopup), "SetDataName", typeof(MoreSaves), prefix: nameof(Naming), postfix: nameof(GameOverNamed));
            if (!hooked) Kit.Warn("[more saves] a hook is missing: the game keeps its 20 files");
        }

        // --- the files -----------------------------------------------------------------------------------------------

        // Whose saves the game shows now: the mod's tag ("game": the game's own), and the list's folder for a mod with one
        // save list per seed ("<tag>/<seed>"). Read from what the game's first slot is called: every mod has its own copy of
        // the kit, and only the running one renames it.
        internal static (string Tag, string ListFolder) Owner()
        {
            string first = FileOperationUtility.ConvertSha256("slot1.sav") ?? "";
            int cut = first.LastIndexOf('/');
            if (cut > 0) return (first.Substring(0, first.IndexOf('/')), first.Substring(0, cut));
            var tag = GameFeatures.SaveTags?.FirstOrDefault(t => ModSaves.FileName($"{t}_slot1.sav") == first);
            return (tag ?? "game", null);
        }

        static string AddedTo()
        {
            var (tag, list) = Owner();
            return list ?? $"{AddedFolder}/{(tag == "game" ? "Game" : tag)}";
        }

        public static bool FileName(string targetName, ref string __result)
        {
            try
            {
                if (targetName == null || SlotName.Match(targetName) is not { Success: true } m || !int.TryParse(m.Groups[1].Value, out int slot) || !IsOurs(slot)) return true;
                __result = $"{AddedTo()}/{ModSaves.FileName(targetName)}";
                return false;
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("more saves name", e);
                return true;
            }
        }

        // After the game's own update and before anything is drawn: a list that opened or turned its page this frame shows its
        // rows, its place and its page number as they stay, from its first frame.
        internal static void Late()
        {
            if (!hooked) return;
            if (scrolled != null)
            {
                var list = scrolled;
                scrolled = null;
                try { Scroll(list); } catch (Exception e) { Hooks.WarnOnce("more saves scroll", e); }
            }
            try { ShowPage(); }
            catch (Exception e) { Hooks.WarnOnce("more saves page", e); }
        }

        // The game has read its slots (at the start, and again when a mod changes its list): 20 files are there, ours aren't.
        public override void Update()
        {
            if (!hooked) return;
            var slots = SaveSlotManager.instance?.SaveSlotDataList;
            if (slots == null || slots.Count < GameFiles) return;
            if (slots[slots.Count - 1]?.Id >= FirstAdded) return;
            try { Add(slots); }
            catch (Exception e)
            {
                hooked = false;
                Kit.Error($"[more saves] off for this session: {e}");
            }
        }

        static void Add(Il2CppSystem.Collections.Generic.List<SaveSlotData> slots)
        {
            var manager = SaveSlotManager.Instance();
            int mine = ++generation;
            reading.Clear();
            float asked = Time.realtimeSinceStartup;
            int found = 0;
            bool any = Directory.Exists(Path.GetDirectoryName(SaveFiles.PathOf(FirstAdded)));
            for (int id = FirstAdded; id <= Autosave3; id++)
            {
                int slot = id;
                Put(new SaveSlotData { Id = slot });
                if (!any || !File.Exists(SaveFiles.PathOf(slot))) continue;
                reading.Add(slot);
                found++;
                manager.LoadSlotUniTask(slot, (Il2CppSystem.Action<SaveSlotData>)(Action<SaveSlotData>)(data =>
                {
                    if (mine != generation || !reading.Remove(slot)) return;   // another list by now, or saved to since
                    if (data != null)
                    {
                        data.Id = slot;   // an autosave's file still says 21
                        Put(data);
                    }
                    if (reading.Count == 0) Kit.Info($"[more saves] {found} read in {Time.realtimeSinceStartup - asked:0.00} s");
                }));
            }
            Kit.Info($"[more saves] files 21-100 and two older autosaves: {found} hold a save ({AddedTo()})");

            void Put(SaveSlotData data)
            {
                if (data.Id >= Autosave2) { older[data.Id - Autosave2] = data; return; }
                for (int i = slots.Count - 1; i >= 0; i--)
                    if (slots[i]?.Id == data.Id) { slots[i] = data; return; }
                slots.Add(data);
            }
        }

        // --- saving --------------------------------------------------------------------------------------------------

        // The autosave about to be replaced
        public sealed class Previous
        {
            internal SaveSlotData Data;
            internal byte[] File;
            internal List<(string Path, byte[] Content)> Beside;
        }

        public static void Saving(SaveSlotManager __instance, int __0, out Previous __state)
        {
            __state = null;
            try
            {
                if (IsOurs(__0)) Directory.CreateDirectory(Path.GetDirectoryName(SaveFiles.PathOf(__0)));   // the game's writer doesn't
                if (!On || __0 != SaveSlotManager.AutoSlotId || SaveFiles.ReadIfPresent(SaveFiles.PathOf(__0)) is not { } file) return;
                var data = __instance.AutoSlot;
                if (data == null || string.IsNullOrEmpty(data.UserData)) return;
                __state = new Previous
                {
                    Data = data, File = file,
                    Beside = SaveFiles.Sidecars(__0).Select(p => (SaveFiles.Renamed(p, Autosave2), File.ReadAllBytes(p))).ToList()
                };
            }
            catch (Exception e) { Hooks.WarnOnce("more saves before a save", e); }
        }

        // (a mod, or a test run, can refuse the save: then the autosaves stay as they are)
        public static void Saved(int __0, bool __runOriginal, FileOperationUtility.ResultCode __result, Previous __state)
        {
            if (!__runOriginal || __result != FileOperationUtility.ResultCode.Success) return;
            reading.Remove(__0);
            if (__state == null) return;
            try
            {
                string second = SaveFiles.PathOf(Autosave2), third = SaveFiles.PathOf(Autosave3);
                Directory.CreateDirectory(Path.GetDirectoryName(second));
                foreach (var path in SaveFiles.Sidecars(Autosave3)) File.Delete(path);
                if (File.Exists(second)) File.Move(second, third, true);
                foreach (var path in SaveFiles.Sidecars(Autosave2)) File.Move(path, SaveFiles.Renamed(path, Autosave3), true);
                SaveFiles.Write(second, __state.File);
                foreach (var (path, content) in __state.Beside) SaveFiles.Write(path, content);

                reading.Remove(Autosave2);
                reading.Remove(Autosave3);
                if (older[0] != null) older[0].Id = Autosave3;
                older[1] = older[0];
                __state.Data.Id = Autosave2;
                older[0] = __state.Data;
            }
            catch (Exception e) { Hooks.WarnOnce("older autosaves", e); }
        }

        // --- the list ------------------------------------------------------------------------------------------------

        // A Save or Load list and the page it is on
        sealed class View
        {
            internal SaveListController List;
            internal int Page;
            internal bool Ready;   // the game has made its own rows
            internal readonly Stack<SaveContentController> Spare = new();   // rows a shorter page has no use for, hidden
        }

        static readonly List<View> views = new List<View>();

        static View ViewOf(SaveListController list)
        {
            views.RemoveAll(v => v.List == null);
            var view = views.Find(v => v.List.Pointer == list.Pointer);
            if (view == null) views.Add(view = new View { List = list });
            return view;
        }

        static int PageOf(int slot) => IsFile(slot) ? (FileNumber(slot) - 1) / GameFiles : 0;

        // The Save and Load windows build their rows' data here each time they draw them: only the page's files stay in it,
        // the older autosaves go under the newest, and there is a row for each.
        public static void Listed(SaveListController __instance)
        {
            try
            {
                var data = __instance.DataList;
                var rows = __instance.contentList;
                bool loading = __instance.currentMode != 0;
                int games = GameFiles + (loading ? 2 : 0);
                if (data == null || rows == null || data.Count < games) return;
                var view = ViewOf(__instance);
                view.Ready |= rows.Count >= games;
                int page = On && view.Ready ? view.Page : view.Page = 0;
                for (int i = data.Count - 1; i >= 0; i--)
                {
                    int slot = data[i]?.Id ?? 0;
                    bool special = slot == SaveSlotManager.AutoSlotId || slot == SaveSlotManager.SuspendedSlotId;
                    if ((special ? 0 : (FileNumber(slot) - 1) / GameFiles) != page)
                        data.RemoveAt(i);
                }
                if (!view.Ready) return;
                if (On && loading && data.Count > 0 && data[0]?.Id == SaveSlotManager.AutoSlotId)
                    for (int i = 0; i < older.Length; i++) if (older[i] != null) data.Insert(1 + i, older[i]);
                if (On) Exist(data);
                if (rows.Count < data.Count) Make(view, data.Count);
                else if (rows.Count > data.Count) Drop(view, data.Count);
            }
            catch (Exception e) { Hooks.WarnOnce("more saves rows", e); }
        }

        // The list opens on the latest save: on that save's page.
        public static void ToLatest(SaveListController __instance)
        {
            if (!On) return;
            try
            {
                var manager = SaveSlotManager.Instance();
                var latest = manager.GetLatestSaveSlotData(true, false);
                if (latest?.Id == SaveSlotManager.SuspendedSlotId && __instance.currentMode == 0) latest = manager.GetLatestSaveSlotData(true, true);
                int page = PageOf(latest?.Id ?? 0);
                var view = ViewOf(__instance);
                if (view.Page == page) return;
                view.Page = page;
                __instance.UpdateView();
            }
            catch (Exception e) { Hooks.WarnOnce("more saves latest", e); }
        }

        // --- turning the page ----------------------------------------------------------------------------------------

        static float turnedAt;

        // the list this cursor belongs to
        static View Under(Cursor cursor)
        {
            if (!On || cursor == null) return null;
            foreach (var view in views)
                if (view.Ready && view.List != null && view.List.selectCursor?.Pointer == cursor.Pointer) return view;
            return null;
        }

        // rows above the page's first file
        static int Extra(View view) => Math.Max(0, view.List.contentList.Count - GameFiles);

        static void Turn(View view, int page, Func<int> row)
        {
            var list = view.List;
            view.Page = (page + Pages) % Pages;
            turnedAt = Time.unscaledTime;
            list.UpdateView();
            var cursor = list.selectCursor;
            cursor.Index = Math.Clamp(row(), 0, list.contentList.Count - 1);
            list.SelectContent(cursor, 0);
            ScrollSoon(list);
        }

        // The hand on a file, on its page
        internal static void GoTo(SaveListController list, int slot)
        {
            int Row()
            {
                for (int i = 0; i < list.DataList.Count; i++) if (list.DataList[i]?.Id == slot) return i;
                return list.selectCursor.Index;
            }
            var view = Under(list.selectCursor);
            if (view != null && view.Page != PageOf(slot)) { Turn(view, PageOf(slot), Row); return; }
            int now = list.selectCursor.Index, row = Row();
            if (row == now) return;
            list.selectCursor.Index = row;
            // as far as it has to scroll, as the game's own steps do
            list.SelectContent(list.selectCursor, row > now ? Last.UI.CustomScrollView.WithinRangeType.Down : Last.UI.CustomScrollView.WithinRangeType.Up);
        }

        // Down on the last row and Up on the first (from the last page to the first and back only on a fresh press, as the
        // game goes round its own lists)
        public static bool Next(Cursor __instance, bool __2) => !Step(__instance, 1, __2);
        public static bool Back(Cursor __instance, bool __2) => !Step(__instance, -1, __2);

        static bool Step(Cursor cursor, int by, bool round)
        {
            var view = Under(cursor);
            if (view == null) return false;
            try
            {
                int row = cursor.Index + by, page = view.Page + by;
                if (row >= 0 && row < view.List.contentList.Count || !round && (page < 0 || page >= Pages)) return false;
                Turn(view, page, () => by > 0 ? 0 : int.MaxValue);
                return true;
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("more saves step", e);
                return false;
            }
        }

        // The page buttons: the same row of the next page (the game's own jump is three rows)
        public static bool NextPage(Cursor __instance) => !Leaf(__instance, 1);
        public static bool PreviousPage(Cursor __instance) => !Leaf(__instance, -1);

        static bool Leaf(Cursor cursor, int by)
        {
            var view = Under(cursor);
            if (view == null) return false;
            try
            {
                if (Time.unscaledTime - turnedAt < .2f) return true;   // held: not a page every 0.05 s
                int row = Math.Max(0, cursor.Index - Extra(view));
                Turn(view, view.Page + by, () => row + Extra(view));
                return true;
            }
            catch (Exception e)
            {
                Hooks.WarnOnce("more saves turn", e);
                return false;
            }
        }

        // The button bar's "Scroll Page" says which page this is, and a click on its left or right half turns it.
        static KeyIconController pageIcon;
        static View pageView;
        static int pageLooks;
        static bool pageBusy;
        static LayoutElement pageWidth;      // the page label is as wide on every page: the bar's other buttons stay put
        static (IntPtr Font, int Size) pageMeasured;

        static bool IsPageIcon(KeyIconController icon)
        {
            if (icon == null || !icon.isActiveAndEnabled || icon.keys == null) return false;
            foreach (var key in icon.keys) if (key?.Pointer == MenuKey.PageUp.Pointer) return true;
            return false;
        }

        static void ShowPage()
        {
            var view = !On ? null : views.Find(v => v.Ready && v.List != null && v.List.isActiveAndEnabled);
            bool opened = view != pageView;
            if (opened && pageIcon != null)
            {
                KeepWidth(null);
                pageIcon.UpdateView();   // the game's own words again
            }
            pageView = view;
            if (view == null)
            {
                pageIcon = null;
                return;
            }
            // a question opened over the list has another bar, and the list's own is back when it closes
            bool busy = view.List.OnKeyAction == null;
            if (busy != pageBusy) { pageBusy = busy; pageLooks = 0; }
            if (!IsPageIcon(pageIcon))
            {
                KeepWidth(null);
                pageIcon = null;
                if (opened) pageLooks = 0;
                if (++pageLooks > 10 && Time.frameCount % 10 != 0) return;   // a bar without one
                foreach (var icon in Object.FindObjectsOfType<KeyIconController>())
                    if (IsPageIcon(icon)) { pageIcon = icon; break; }
                if (pageIcon == null) return;
            }
            var text = pageIcon.view?.KeyText;
            string label = $"Page {view.Page + 1}/{Pages}";
            if (text != null && text.text != label) text.text = label;
            KeepWidth(text);

            if (!Input.GetMouseButtonDown(0) || SaveActions.Asking) return;
            var rect = pageIcon.transform.TryCast<RectTransform>();
            var camera = pageIcon.GetComponentInParent<Canvas>()?.rootCanvas?.worldCamera;
            if (rect == null || !RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, Input.mousePosition, camera, out var at) || !rect.rect.Contains(at)) return;
            Leaf(view.List.selectCursor, at.x < rect.rect.center.x ? -1 : 1);
        }

        // The widest page's width for the label, or its own again (null)
        static void KeepWidth(Text text)
        {
            if (text == null)
            {
                if (pageWidth != null) pageWidth.preferredWidth = -1f;
                pageWidth = null;
                return;
            }
            var now = (text.font?.Pointer ?? IntPtr.Zero, text.fontSize);
            if (pageWidth != null && pageWidth.gameObject.Pointer == text.gameObject.Pointer && pageMeasured == now) return;
            KeepWidth(null);
            var settings = text.GetGenerationSettings(Vector2.zero);
            float widest = 0f;
            for (int page = 1; page <= Pages; page++)
                widest = Mathf.Max(widest, text.cachedTextGeneratorForLayout.GetPreferredWidth($"Page {page}/{Pages}", settings) / text.pixelsPerUnit);
            text.cachedTextGeneratorForLayout.Invalidate();
            pageWidth = text.gameObject.GetComponent<LayoutElement>() ?? text.gameObject.AddComponent<LayoutElement>();
            pageWidth.layoutPriority = 2;
            pageWidth.preferredWidth = Mathf.Ceil(widest);
            pageMeasured = now;
        }

        // Which slots hold a save is a list the game keeps in a file Steam Cloud syncs, and our files aren't synced: another
        // machine's would show here as damaged. What is on this disk decides.
        static void Exist(Il2CppSystem.Collections.Generic.List<SaveSlotData> data)
        {
            var exist = SaveSlotManager.Instance().ExistenceSaveSlots;
            for (int i = 0; i < data.Count; i++)
            {
                int slot = data[i]?.Id ?? 0;
                if (!IsOurs(slot) || !string.IsNullOrEmpty(data[i].TimeStamp)) continue;
                exist[slot] = !reading.Contains(slot) && File.Exists(SaveFiles.PathOf(slot));
            }
        }

        static void Make(View view, int count)
        {
            var list = view.List;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var rows = list.contentList;
            int had = rows.Count;
            while (rows.Count < count && view.Spare.Count > 0)
            {
                var row = view.Spare.Pop();
                if (row == null) continue;
                row.gameObject.SetActive(true);
                rows.Add(row);
            }
            if (rows.Count == count) return;
            while (rows.Count < count)
            {
                var row = list.CreateContent();
                row.ClickController?.SetContentIndex(rows.Count);
                rows.Add(row);
            }
            list.InitializeButton();
            Kit.Info($"[more saves] {list.transform.root.name}: {count - had} more rows in {clock.ElapsedMilliseconds} ms");
        }

        // (hidden, not destroyed: a destroyed row keeps its place in the list until the frame is over)
        static void Drop(View view, int count)
        {
            var list = view.List;
            var rows = list.contentList;
            var cursor = list.selectCursor;
            if (cursor != null && cursor.Index >= count)
            {
                // off the rows that go (the cursor hangs on its row)
                cursor.Index = 0;
                list.SelectContent(cursor, 0);
            }
            for (int i = rows.Count - 1; i >= count; i--)
            {
                var row = rows[i];
                rows.RemoveAt(i);
                row.gameObject.SetActive(false);
                view.Spare.Push(row);
            }
        }

        // An older autosave is drawn as the autosave it was (the game knows its row by the slot), with its place after the name.
        public static void Showing(SaveSlotData __0, out int __state)
        {
            __state = __0?.Id ?? 0;
            if (__state >= Autosave2 && __state <= Autosave3) __0.Id = SaveSlotManager.AutoSlotId;
        }

        public static void Shown(SaveListController __instance, SaveSlotData __0, int __1, int __state)
        {
            try
            {
                if (__0 == null) return;
                bool autosave = __state >= Autosave2 && __state <= Autosave3;
                if (autosave) __0.Id = __state;
                var rows = __instance.contentList;
                if (!On || rows == null || __1 < 0 || __1 >= rows.Count) return;
                if (autosave) rows[__1].SetSlotNameText($"{rows[__1].slotName} {__state - Autosave2 + 2}");
                // the Load list counts from the row, and the Save list's game number is the slot's
                else if (__state != SaveSlotManager.AutoSlotId && __state != SaveSlotManager.SuspendedSlotId)
                    rows[__1].SetSlotNumText(FileNumber(__state).ToString());
            }
            catch (Exception e) { Hooks.WarnOnce("more saves row", e); }
        }

        // The Load list greys an empty row by what the row held before: a turned page reuses rows that held a save.
        // (IsExistData is true for an empty row.)
        public static void Filled(SaveListController __instance)
        {
            try
            {
                var rows = __instance.contentList;
                if (!On || rows == null || __instance.currentMode == 0) return;
                for (int i = 0; i < rows.Count; i++) if (rows[i].IsExistData) rows[i].SetColor(true, false);
            }
            catch (Exception e) { Hooks.WarnOnce("more saves colors", e); }
        }

        // The windows that ask before overwriting or loading (and the game over's) call the save by its slot's id.
        public static void Naming(ref int __0, out int __state)
        {
            __state = __0;
            if (__0 == Autosave2 || __0 == Autosave3) __0 = SaveSlotManager.AutoSlotId;
        }

        public static void PopupNamed(SavePopup __instance, int __state) => Named(__instance.saveContentController, __state);
        public static void GameOverNamed(GameOverLoadPopup __instance, int __state) => Named(__instance.saveContentController, __state);

        static void Named(SaveContentController content, int slot)
        {
            if (content == null || !IsOurs(slot)) return;
            try
            {
                if (slot >= Autosave2) content.SetSlotNameText($"{content.slotName} {slot - Autosave2 + 2}");
                else content.SetSlotNumText(FileNumber(slot).ToString());
            }
            catch (Exception e) { Hooks.WarnOnce("more saves window", e); }
        }

        // The game scrolls by the slot (to the end for 18, 19 and 20) and before a turned page's rows have their place: the row
        // under the cursor decides.
        public static void Opened(SaveListController __instance, bool __0, bool __1)
        {
            if (__0 && __1) ScrollSoon(__instance);
        }

        public static void CursorReset(SaveListController __instance) => ScrollSoon(__instance);

        static void ScrollSoon(SaveListController list)
        {
            if (!On) return;
            try { Scroll(list); }
            catch (Exception e) { Hooks.WarnOnce("more saves scroll", e); }
            scrolled = list;   // again once the game's update is done: rows shown just now have no place yet (Late)
        }

        static void Scroll(SaveListController list)
        {
            var rows = list?.contentList;
            if (rows == null || rows.Count < 3 || list.selectCursor == null || !list.isActiveAndEnabled) return;
            var content = list.view?.ContentParent?.GetComponent<RectTransform>();
            if (content != null) LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            list.SetScroll(Math.Clamp(list.selectCursor.Index, 0, rows.Count - 3));
            if (content != null) content.GetComponentInParent<ScrollRect>()?.Rebuild(CanvasUpdate.PostLayout);   // its bar follows on this frame, not the next
        }

        // --- tests ---------------------------------------------------------------------------------------------------

        internal static void RegisterTests()
        {
            Harness.Register("moresaves", args =>
            {
                if (args.Length == 2 && args[0] == "save" && int.TryParse(args[1], out int slot))
                {
                    if (!TestRun.WritesSaves) return "error: this run writes no saves (savesandbox=DIR writesaves=1)";
                    var result = SaveSlotManager.Instance().Save(slot, null, false);
                    return $"more saves: saved slot {slot}: {result}";
                }
                if (args.Length == 1 && args[0] == "title")   // each frame until it's there: the title's own Load list
                {
                    var title = Object.FindObjectOfType<TitleWindowController>();
                    if (title == null) return "error: not on the title";
                    if (!HarnessTitle.AtMenu(title)) return "title: its menu isn't open yet";
                    title.SetCommand(Last.Defaine.TitleCommandId.LoadGame, TitleWindowController.State.Select, false, true);
                    return "title: Load Game chosen";
                }
                return Describe();
            }, "moresaves [save <slot> | title]: the added files, the autosaves and the open list");
        }

        static string Describe()
        {
            var manager = SaveSlotManager.Instance();
            var slots = manager?.SaveSlotDataList;
            string text = $"more saves {(On ? "on" : "off")}: {slots?.Count ?? 0} files, {reading.Count} still being read; in {AddedTo()}";
            string Of(SaveSlotData a) => string.IsNullOrEmpty(a?.TimeStamp) ? "empty" : $"#{a.Id} {a.PlayTime:0}s map {ModSaves.MapId(a)}";
            text += $"; autosaves {Of(manager?.AutoSlot)} | {Of(older[0])} | {Of(older[1])}";
            foreach (var list in Object.FindObjectsOfType<SaveListController>())
            {
                var rows = list.contentList;
                int at = list.selectCursor?.Index ?? -1;
                if (rows == null || at < 0 || at >= rows.Count) continue;
                string Row(int i) => i < rows.Count ? $"{rows[i].slotName} {rows[i].slotNum}" : "-";
                var bar = list.view?.CustomScrollView?.GetComponentInChildren<ScrollRect>();
                text += $"; {(list.currentMode == 0 ? "save" : "load")} list: page {ViewOf(list).Page + 1} ({pageIcon?.view?.KeyText?.text}), {rows.Count} rows, {list.DataList.Count} data, on row {at} \"{Row(at)}\" slot {rows[at].SlotData?.Id}, " +
                    $"scroll {(bar == null ? -1 : bar.verticalNormalizedPosition):0.000}; first rows {Row(0)}, {Row(1)}, {Row(2)}, {Row(3)}, {Row(4)}; last {Row(rows.Count - 1)}";
            }
            return text;
        }
    }
}
