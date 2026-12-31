using System;
using System.Collections.Generic;
using System.Linq;
using Last.Defaine;
using Last.UI;
using Serial.Template.UI.KeyInput;
using UnityEngine;
using UnityEngine.UI;
using KeyInfo = Last.UI.KeyInput.BattleInfomationController;
using KeyBattle = Last.UI.KeyInput.BattleMenuController;
using KeyCamp = Last.UI.KeyInput.MainMenuController;

namespace BattleOptions
{
    // Move the native panels as units so their cursors, hit areas, and values move with them.
    // Each change has a matching restore when the option is turned off or the screen closes.
    static partial class ClassicMenuLayout
    {
        static readonly List<Action> undo = new List<Action>();
        static KeyCamp camp;
        static Transform owner;
        static string screen;
        static int nextSearch;
        static RectTransform command, enemy, party;
        static bool compactCommand;
        static Transform battleAnchor;
        static Vector3 leftCenter, rightCenter, commandCenter;
        static CommandPlacement placement;
        static KeyInfo battleInfo;
        static CanvasGroup enemyContent;
        static float enemyAlpha;
        static CommandRail commandRail;

        static RectTransform Rect(Transform node) => node == null ? null : node.TryCast<RectTransform>();
        static RectTransform Find(Transform node, string path) => node == null ? null : Rect(node.Find(path));

        internal static void TrackCamp(KeyCamp controller) => camp = controller;

        internal static GameObject CampRoot()
        {
            if (camp == null && Time.frameCount >= nextSearch)
            {
                camp = UnityEngine.Object.FindObjectOfType<KeyCamp>();
                nextSearch = Time.frameCount + 30;
            }
            return camp != null && camp.IsOpne && camp.gameObject.activeInHierarchy ? camp.gameObject : null;
        }

        internal static void Refresh(GameObject battle, GameObject field, InterfaceTheme theme)
        {
            if (theme == null || (battle == null && field == null)) { Restore(); return; }
            if (battle != null)
            {
                if (!theme.Battle.Layout) { Restore(); return; }
                if (owner != battle.transform || screen != "Classic Split")
                {
                    Restore();
                    BindBattle(battle.transform, theme.Battle);
                }
                if (battleAnchor != null)
                {
                    Align(enemy, battleAnchor.TransformPoint(leftCenter));
                    Align(party, battleAnchor.TransformPoint(rightCenter));
                    Align(command, battleAnchor.TransformPoint(commandCenter));
                    if (command.GetSiblingIndex() < battleAnchor.GetSiblingIndex())
                        command.SetSiblingIndex(battleAnchor.GetSiblingIndex());
                }
                if (enemyContent != null)
                    enemyContent.alpha = CoversEnemy ? 0f : enemyAlpha;
                if (hintSweep-- <= 0) { hintSweep = 20; HideBattleHints(battle.transform); }
                return;
            }
            var submenus = camp.mainManuView?.SubMenuParent;
            TickTransition();
            TickClose();
            FitTitles();
            if (Time.frameCount % 15 == 0 || PortraitTurned()) SyncPortrait();
            if (submenus != null)
            {
                if (TryCamp(submenus.transform, "item_info(Clone)", "Items", theme.Field, Items, theme.Field.WideItems)) return;
                if (TryCamp(submenus.transform, "config(Clone)", "Config", theme.Field, Config, theme.Field.WideConfig)) return;
                foreach (var page in Pages)
                    if (TryCamp(submenus.transform, page.Clone, page.Name, theme.Field, Page, theme.Field.WidePages))
                    {
                        if (arrangePending || NewGroupShown()) Arrange();
                        KeepPlaced();
                        SyncOverlays();
                        WatchWindows();
                        if (Time.frameCount % 15 == 0) { Arrange(); StretchWindows(); }
                        RefitRows();
                        return;
                    }
                if (theme.Field.Roster) MakeGuestRoom();
                if (theme.Field.Roster && TryCamp(submenus.transform, "status_info(Clone)", "SNES Roster", theme.Field, Roster,
                    ready: RosterReady))
                {
                    commandRail?.Refresh();
                    SyncRosterPortraits(submenus.transform.Find("status_info(Clone)"));
#if FF6_BUILD
                    ClassicRosterRows.Refresh();
#endif
                    return;
                }
            }
            Restore();
        }

        // ---- a place for another mod's window (GuestWindows.cs) ----

        static float guestRoom;             // how much of the column is given up for it, in the menu's units
        static RectTransform guestPlace;
        static float columnWidth = 460f, columnHeight = 790f;

        static void MakeGuestRoom()
        {
            float room = GuestWindows.Room(columnWidth, columnHeight);
            if (Mathf.Abs(room - guestRoom) < .5f) return;
            if (screen == "SNES Roster") Restore();   // laid out again on this same frame
            guestRoom = room;
        }

        // the main menu's own page, the cursor on its commands (the controller's first state)
        static bool MainPage => camp != null && camp.stateMachine != null && (int)camp.stateMachine.Current == 0;

        // the place made in the column, on the screen now
        static Box GuestPlace(out float unit)
        {
            unit = Mathf.Min(Screen.width / 1920f, Screen.height / 1080f);
            var commands = Find(camp.mainManuView?.CommandMenuParent?.transform, "comand_menu(Clone)/base");
            if (commands == null || commands.rect.width <= 0f) return default;
            var column = GuestWindows.OnScreen(commands);
            unit = column.W / commands.rect.width;
            return screen == "SNES Roster" && guestPlace != null ? GuestWindows.OnScreen(guestPlace) : default;
        }

        static bool Shown(GameObject menu)
        {
            var label = CommandLabel();
            return label == null || (label.isActiveAndEnabled && label.canvasRenderer.GetInheritedAlpha() > .5f);
        }

        internal static void PlaceGuests()
        {
            if (BattleWindowStyle.ThemeFrame() == null) { GuestWindows.LeaveAlone(); return; }   // the remaster's own menu is the other mod's to fit
            var menu = CampRoot();
            if (menu == null) { GuestWindows.Tick(null, false, false, default, Mathf.Min(Screen.width / 1920f, Screen.height / 1080f)); return; }
            var place = GuestPlace(out float unit);
            GuestWindows.Tick(menu, MainPage, Shown(menu), place, unit);
        }

        // one of the command window's labels: the menu's letters and their size
        internal static Text CommandLabel()
        {
            var contents = camp?.commandMenuController?.contents;
            return contents == null || contents.Count == 0 ? null : contents[0]?.NameText?.TryCast<Text>();
        }

        // The SNES games show no button prompts in battle: the remaster's key hints (Auto-Battle, More Commands, the
        // ability and item windows' own) stay hidden under a classic layout. The game builds some of them late and
        // again when the input device changes, so the menu is looked through a few times a second. FF VI's Blitz input
        // bar draws its button inputs (A, L, R) with the same key icon, and those are the input itself, not a hint:
        // they stay (the Deck, 2026-12-03: a Blitz showed only its arrows, "its just up down").
        static readonly HashSet<int> hiddenHints = new HashSet<int>();
        static int hintSweep;

        static void HideBattleHints(Transform root)
        {
            foreach (var node in root.GetComponentsInChildren<RectTransform>(true))
            {
                if (node == null || node.name != "key_help_content" || IsInput(node)) continue;
                int id = node.GetInstanceID();
                if (!hiddenHints.Add(id)) continue;
                var group = node.GetComponent<CanvasGroup>();
                bool added = group == null;
                if (added) group = node.gameObject.AddComponent<CanvasGroup>();
                float alpha = group.alpha;
                bool rays = group.blocksRaycasts;
                group.alpha = 0f;
                group.blocksRaycasts = false;
                undo.Add(() =>
                {
                    hiddenHints.Remove(id);
                    if (group == null) return;
                    if (added) UnityEngine.Object.Destroy(group);
                    else { group.alpha = alpha; group.blocksRaycasts = rays; }
                });
            }
        }

        static bool IsInput(Transform node)
        {
#if FF6_BUILD
            for (var t = node; t != null; t = t.parent)
                if (t.GetComponent<Last.UI.SpecialAbilityCommandImageContent>() != null ||
                    t.GetComponent<Last.UI.KeyInput.SpecialAbilityCommandImageController>() != null) return true;
#endif
            return false;
        }

        static bool CommandsFront => command != null && command.gameObject.activeInHierarchy &&
            battleInfo != null && battleInfo.stateMachine?.Current == KeyInfo.State.CommandSelect;

        // (a compact inset leaves the enemy names their own strip: they stay)
        static bool CoversEnemy => CommandsFront &&
            ((placement == CommandPlacement.Inset && !compactCommand) || placement == CommandPlacement.LeftOverlay);

        static void BindBattle(Transform root, BattleTheme style)
        {
            var menu = BattleUIManager.Instance?.controller?.TryCast<KeyBattle>();
            var info = menu?.infomationController;
            var c = Rect(info?.commandSelectController?.view?.transform);
            var e = Rect(info?.enemyInfoController?.view?.transform);
            var p = Rect(info?.playerInfoController?.view?.transform);
            if (c == null || e == null || p == null || !e.gameObject.activeInHierarchy ||
                !p.gameObject.activeInHierarchy || e.rect.width <= 0 || p.rect.width <= 0) return;

            // The command window and the enemy/party group are siblings in the PR keyboard HUD.
            var statusGroup = e.parent;
            if (statusGroup == null || c.parent != statusGroup.parent || p.parent != statusGroup) return;
            owner = root;
            screen = "Classic Split";
            command = c;
            enemy = e;
            party = p;
            battleAnchor = statusGroup;
            battleInfo = info;
            placement = style.Command;
            SnapWindows(info);
            compactCommand = placement == CommandPlacement.Inset && style.EffectiveCommandWidth < .85f;

            var right = p.TransformPoint(new Vector3(p.rect.xMax, p.rect.center.y));
            var rightInStatus = statusGroup.InverseTransformPoint(right);
            float span = e.rect.width + p.rect.width + c.rect.width;
            // All layouts measure within this port's original HUD safe area.
            float leftWidth = Mathf.Round(span * style.EnemyWidth);
            float split = rightInStatus.x - span + leftWidth;
            float left = split - leftWidth;
            float height = Mathf.Round(p.rect.height * style.Height);
            float y = rightInStatus.y + (height - p.rect.height) / 2f;
            float commandWidth = Mathf.Round(leftWidth * style.EffectiveCommandWidth);
            bool centered = placement == CommandPlacement.Center;
            float enemyContentWidth = centered ? leftWidth - commandWidth : leftWidth;
            leftCenter = new Vector3(left + enemyContentWidth / 2f, y, rightInStatus.z);
            rightCenter = new Vector3((split + rightInStatus.x) / 2f, y, rightInStatus.z);
            commandCenter = placement switch
            {
                CommandPlacement.Inset when compactCommand => new Vector3(left + leftWidth * .80f, y, rightInStatus.z),
                CommandPlacement.LeftOverlay => new Vector3(left + commandWidth / 2f, y, rightInStatus.z),
                CommandPlacement.Raised => new Vector3(split - commandWidth * .47f, y + height - 25f, rightInStatus.z),
                CommandPlacement.Center => new Vector3(split - commandWidth / 2f, y, rightInStatus.z),
                _ => leftCenter,
            };

            if (centered)
            {
                SetWidth(e, enemyContentWidth);
                SetWidth(c, commandWidth);
                FitEnemyList(e, info.enemyInfoController, e.rect.xMin, e.rect.width);
            }
            BattlePanel(e, new Vector2(leftWidth, height), "Enemy list", new Vector2((leftWidth - enemyContentWidth) / 2f, 0));
            BattlePanel(p, new Vector2(span - leftWidth - 5, height), "Party status");
            // Center a compact inset around the native cursor and command labels.
            // The larger enemy window remains underneath it.
            float insetShift = compactCommand ? (commandWidth - leftWidth * .85f) / 2f + leftWidth * .05f : 0f;
            float commandFrame = commandWidth;
            if (compactCommand)
            {
                // FF VI: the window runs on to the enemy window's right border, and the enemy names stay readable in
                // the part of their window it leaves free (they were hidden whenever the commands were up)
                float frameLeft = leftWidth * .80f + insetShift - commandWidth / 2f; // from the enemy window's left edge
                commandFrame = leftWidth - frameLeft;
                insetShift = frameLeft + commandFrame / 2f - leftWidth * .80f;
                FitEnemyList(e, info.enemyInfoController, e.rect.center.x - leftWidth / 2f, frameLeft - 4f);
            }
            BattlePanel(c, new Vector2(commandFrame, height - 2), "Command window", new Vector2(insetShift, 0));
            float growth = height - p.rect.height;
            Move(Find(statusGroup.parent, "icon_root"), new Vector2(0, growth / 2f + 6f));
            var auto = Rect(menu.view?.AutoButtonParent?.transform) ?? Find(root, "menu_parent(Clone)/notch_root/auto_icon");
            Move(auto, new Vector2(0, growth + 6f));
            BringInFront(c, statusGroup);
            var labels = !centered && placement != CommandPlacement.Raised ? info.enemyInfoController.view.ContentsParent : null;
            if (labels == null) return;
            enemyContent = labels.GetComponent<CanvasGroup>();
            if (enemyContent == null)
            {
                enemyContent = labels.AddComponent<CanvasGroup>();
                var added = enemyContent;
                undo.Add(() => { if (added != null) { added.alpha = 1f; UnityEngine.Object.Destroy(added); } });
            }
            else
            {
                var existing = enemyContent;
                float previous = existing.alpha;
                undo.Add(() => { if (existing != null) existing.alpha = previous; });
            }
            enemyAlpha = enemyContent.alpha;
        }

        // The PR animates its battle windows open and closed (the battle info's baseAnimator, Open/Close/Wait triggers:
        // the command window fades and slides in). The SNES games just draw them: that animator runs fast enough to
        // finish within a frame.
        static int snappedAnimators;
        const float SnapSpeed = 60f;

        static void SnapWindows(KeyInfo info)
        {
            snappedAnimators = 0;
            var animator = info == null ? null : info.baseAnimator;
            if (animator == null) return;
            var speed = animator.speed;
            undo.Add(() => { if (animator != null) animator.speed = speed; });
            animator.speed = SnapSpeed;
            snappedAnimators = 1;
        }

        static void Align(RectTransform panel, Vector3 center)
        {
            if (panel == null) return;
            var shift = center - panel.TransformPoint(panel.rect.center);
            if (shift.sqrMagnitude > 0.0001f) panel.position += shift;
        }

        static void BattlePanel(RectTransform panel, Vector2 size, string title, Vector2 offset = default)
        {
            var position = panel.anchoredPosition3D;
            undo.Add(() => { if (panel != null) panel.anchoredPosition3D = position; });
            HideFrame(panel.Find("battle_window"));
            AddFrame(panel, panel.rect.center + offset, size, title);
        }

        static void SetWidth(RectTransform panel, float width)
        {
            var sizeDelta = panel.sizeDelta;
            undo.Add(() => { if (panel != null) panel.sizeDelta = sizeDelta; });
            panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        }

        // the enemy rows' names and counts within a strip of their window (from its left edge, in the panel's space)
        static void FitEnemyList(RectTransform panel, Last.UI.KeyInput.BattleEnemyInfomationController controller, float from, float room)
        {
            var rows = controller.contentList;
            if (rows == null) return;
            // a tile clear of the left border, as the SNES lists start (the names sat against it); the count keeps
            // room for two digits, so the names lose no width
            const float padLeft = 30f, padRight = 14f;
            float countWidth = Mathf.Min(room * .16f, 48f);
            float nameWidth = room - padLeft - padRight - countWidth;
            float left = from + padLeft;
            foreach (var row in rows)
            {
                var view = row?.view;
                PlaceEnemyLabel(panel, view?.nameText?.rectTransform, left, nameWidth);
                PlaceEnemyLabel(panel, view?.countText?.rectTransform, left + nameWidth, countWidth);
                // the row's target highlight (lit while that group is targeted) follows the name and count, a little
                // wider than both; left where it was, it sat over the old, wider row and ran under the command window
                PlaceEnemyLabel(panel, view?.focusImage?.rectTransform, left - FocusMargin, nameWidth + countWidth + 2 * FocusMargin);
            }
        }

        const float FocusMargin = 6f;

        static void PlaceEnemyLabel(RectTransform panel, RectTransform label, float left, float width)
        {
            if (label == null || width <= 0) return;
            var position = label.anchoredPosition3D;
            undo.Add(() => { if (label != null) label.anchoredPosition3D = position; });
            var local = panel.InverseTransformPoint(label.TransformPoint(label.rect.center));
            local.x = left + width / 2f;
            SetWidth(label, width);
            Align(label, panel.TransformPoint(local));
        }

        static bool TryCamp(Transform menu, string name, string layout, FieldTheme theme,
            Action<RectTransform, FieldTheme> apply, bool enabled = true, Func<RectTransform, bool> ready = null)
        {
            var panel = Find(menu, name);
            if (panel == null || !panel.gameObject.activeInHierarchy) return false;
            if (enabled && owner == panel && screen == layout) return true;
            if (enabled && ready != null && !ready(panel)) return false;
            // the SNES pages open over the old screen (FF IV's wipe, the fades through black): keep a picture of it
            if (enabled && layout != "SNES Roster" && screen == "SNES Roster" && owner != null && theme.Transition != PageTransition.None)
                SnapOldScreen(Rect(owner), panel, theme.Transition == PageTransition.Wipe);
            // and close back to the main menu the way they opened (FF IV's Status: the page wipes up, the tab drops
            // back into the command window): a picture of the page before its layout is undone
            bool closing = enabled && layout == "SNES Roster" && screen != null && screen != "SNES Roster" && owner != null &&
                           theme.Transition == PageTransition.Wipe;
            if (closing) SnapClosingPage(Rect(owner));
            keepClose = closing;
            try { Restore(); }
            finally { keepClose = false; }
            if (!enabled) return true;
            owner = panel;
            screen = layout;
            // the transition starts first: the page's tab (FF IV's, with the flying face) begins its motion as it is drawn
            if (layout != "SNES Roster") StartTransition(panel, theme.Transition);
            apply(panel, theme);
            if (closing) StartClose();
            return true;
        }

        static float RailWidth() => Find(camp.mainManuView?.CommandMenuParent?.transform, "comand_menu(Clone)/base")?.rect.width ?? 0f;

        static bool RosterReady(RectTransform panel)
        {
            // The view may be active before its child windows exist on the first open.
            // Leave it unbound so the next refresh can try again when both windows have dimensions.
            var roster = Find(panel, "root/window");
            return panel.rect.width > 0 && roster != null && roster.rect.height > 0 && RailWidth() > 0;
        }

        static void Roster(RectTransform panel, FieldTheme theme)
        {
            float rail = RailWidth();
            if (rail <= 0) return;
            Move(panel, new Vector2(-rail, 0));
            var menu = camp.mainManuView;
            var commands = Rect(menu.CommandMenuParent.transform);
            var roster = Find(panel, "root/window");
            var railPanel = Find(commands, "comand_menu(Clone)/base");
            float gap = 8f;
            float rosterWidth = Mathf.Round((panel.rect.width + rail) * theme.RosterWidth);
            float extraRail = panel.rect.width - rosterWidth;
            float railHeight = roster != null && railPanel != null ? Mathf.Round(roster.rect.height * theme.RailHeight) : 0f;
            Move(commands, new Vector2(rosterWidth, 0));
            BringInFront(commands, menu.SubMenuParent.transform);
            var play = Find(camp.transform, "PlayInfoParent");
            Move(play, new Vector2(rosterWidth, 0));
            if (theme.Rail != FieldRail.Standard) BringInFront(play, menu.SubMenuParent.transform);

            if (roster == null || railPanel == null) return;
            HideFrame(roster.Find("window"));
            var frame = AddFrame(roster, roster.rect.center - new Vector2((extraRail + gap) / 2f, 0f),
                new Vector2(rosterWidth - gap, roster.rect.height), "Party roster");
            var rows = roster.GetComponentsInChildren<StatusWindowContentViewBase>(true);
#if FF6_BUILD
            if (PrKit.Game.Current == PrKit.PrGame.FF6) ClassicRosterRows.Bind(frame, rows);
#endif
            foreach (var row in rows)
            {
                var shift = new Vector2(-extraRail - gap, 0);
                Move(Rect(row.fixedNextText?.transform), shift);
                Move(Rect(row.nextExpText?.transform), shift);
#if FF3_BUILD
                // FF III adds Job Level to the roster row. Its native right-aligned
                // labels remain under the command rail when the classic frame narrows.
                FitFf3RosterRow(frame, row);
#endif
#if FF5_BUILD
                // FF V's ABP (label, current / needed) right-aligns over the Next column: it moves with it, or the
                // needed ABP ends up under the command rail
                foreach (var text in RowTexts(row, AbpTexts)) Move(text.rectTransform, shift);
#endif
                var line = Rect(row.lineImage?.transform);
                if (line != null)
                {
                    var size = line.sizeDelta;
                    undo.Add(() => { if (line != null) line.sizeDelta = size; });
                    line.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, line.rect.width - extraRail - gap);
                    Move(line, new Vector2(-line.pivot.x * (extraRail + gap), 0));
                }
            }

            float railWidth = rail + extraRail;
            float timeHeight = Mathf.Round(roster.rect.height * theme.TimeHeight);
            float statsHeight = roster.rect.height - railHeight - timeHeight - gap * 2f;
            columnWidth = railWidth;
            columnHeight = roster.rect.height;
            bool steps = Find(play, "player_info(Clone)/PlayInfo/hosu")?.gameObject.activeInHierarchy == true;
            if (guestRoom > 0f)
                (railHeight, timeHeight, statsHeight) = GuestRules.Column(roster.rect.height, gap, guestRoom, timeHeight, steps);
            HideFrame(railPanel.Find("window"));
            commandRail = new CommandRail(railPanel, camp.commandMenuController, theme.Rail, railWidth, railHeight, extraRail, gap);

            var summary = Find(play, "player_info(Clone)/PlayInfo");
            if (summary == null) return;
#if FF1_BUILD
            HideCrystals(Find(play, "player_info(Clone)/CrystalInfoParent"));
#endif
#if FF3_BUILD
            DisableFf3SummaryLayouts(summary);
#endif
            var layout = summary.GetComponent<LayoutGroup>();
            if (layout != null && layout.enabled)
            {
                undo.Add(() => { if (layout != null) layout.enabled = true; });
                layout.enabled = false;
            }
            var top = summary.InverseTransformPoint(roster.TransformPoint(new Vector3(0, roster.rect.yMax))).y;
            float timeY = top - railHeight - gap - timeHeight / 2f;
            float statsY = timeY - timeHeight / 2f - gap - statsHeight / 2f;
            float x = summary.rect.center.x + extraRail / 2f;
            float timeWidth = railWidth;
            float statsWidth = railWidth;
            if (theme.SplitCounters)
            {
                // the time and steps/gil boxes line up with the command window above them, edge for edge
                AddFrame(summary, new Vector2(x + (railWidth - timeWidth) / 2f, timeY), new Vector2(timeWidth, timeHeight), "Play time");
                AddFrame(summary, new Vector2(x + (railWidth - statsWidth) / 2f, statsY), new Vector2(statsWidth, statsHeight), "Steps and gil");
            }
            else
            {
                float counterHeight = timeHeight + statsHeight + gap;
                AddFrame(summary, new Vector2(x, statsY - statsHeight / 2f + counterHeight / 2f),
                    new Vector2(railWidth, counterHeight), "Play information");
            }
            float right = x + railWidth / 2f;
            AlignSummaryRow(summary, "Time", timeY, right, timeWidth);
            AlignSummaryRow(summary, "hosu", statsY + statsHeight * 0.21f, right, statsWidth);
            // (a window brought down to one line has it in its middle)
            AlignSummaryRow(summary, "Gil", guestRoom > 0f && !steps ? statsY : statsY - statsHeight * 0.21f, right, statsWidth);
            if (guestRoom > 0f)
            {
                CenterLetters(summary, "Time", timeY);
                if (!steps) CenterLetters(summary, "Gil", statsY);
            }
            if (guestRoom > 0f) guestPlace = AddPlace(summary, new Vector2(x, top - roster.rect.height + guestRoom / 2f), new Vector2(railWidth, guestRoom));
#if FF3_BUILD
            // FF III's value fields draw past their RectTransform bounds. Leave
            // room inside the narrow classic counters for the visible glyphs.
            ShiftFf3CounterValue(summary, "Time");
            ShiftFf3CounterValue(summary, "hosu");
            ShiftFf3CounterValue(summary, "Gil");
#endif
            foreach (var image in summary.GetComponentsInChildren<Image>(true))
                if (image.sprite?.name == "UI_Common_WhiteLine01") HideImage(image);
        }

#if FF3_BUILD
        static void DisableFf3SummaryLayouts(RectTransform summary)
        {
            foreach (var name in new[] { "Time", "hosu", "Gil" })
            {
                var group = Find(summary, name)?.GetComponent<LayoutGroup>();
                if (group == null || !group.enabled) continue;
                undo.Add(() => { if (group != null) group.enabled = true; });
                group.enabled = false;
            }
        }

        static void ShiftFf3CounterValue(RectTransform summary, string name)
        {
            var row = Find(summary, name);
            if (row == null) return;
            foreach (var text in row.GetComponentsInChildren<Text>(true))
                if (text.name.StartsWith("UserTimeText", StringComparison.Ordinal))
                    MoveSummaryText(summary, text.rectTransform, -48f);
        }

        static bool Shown(Text text) => text != null && text.isActiveAndEnabled && !string.IsNullOrWhiteSpace(text.text);

        static Vector2 TextSpan(RectTransform frame, Text text)
        {
            var rect = text.rectTransform;
            var bounds = rect.rect;
            float width = text.preferredWidth;
            if (text.horizontalOverflow == HorizontalWrapMode.Wrap) width = Mathf.Min(width, bounds.width);
            float left = text.alignment switch
            {
                TextAnchor.UpperRight or TextAnchor.MiddleRight or TextAnchor.LowerRight => bounds.xMax - width,
                TextAnchor.UpperCenter or TextAnchor.MiddleCenter or TextAnchor.LowerCenter => bounds.center.x - width / 2f,
                _ => bounds.xMin,
            };
            return new Vector2(
                frame.InverseTransformPoint(rect.TransformPoint(new Vector3(left, 0f))).x,
                frame.InverseTransformPoint(rect.TransformPoint(new Vector3(left + width, 0f))).x);
        }

        static void FitFf3RosterRow(RectTransform frame, StatusWindowContentViewBase row)
        {
            // The staggered Gil panel sits slightly in front of the roster's right edge.
            // Reserve its overlap plus a little breathing room for both right-hand values.
            float safeRight = frame.rect.xMax - 70f;
            var job = new[] { row.fixedJobLevel, row.jobLevelText, row.fiexdJobLevelText, row.currentJobLevelText };
            float jobRight = float.NegativeInfinity;
            foreach (var text in job) if (Shown(text)) jobRight = Mathf.Max(jobRight, TextSpan(frame, text).y);
            float jobShift = Mathf.Max(0f, jobRight - safeRight);
            if (jobShift > 0f)
                foreach (var text in job) if (Shown(text)) Move(text.rectTransform, new Vector2(-jobShift, 0f));

            var value = row.nextExpText;
            if (!Shown(value)) return;
            var valueSpan = TextSpan(frame, value);
            // FF III's Gil frame projects farther left than the roster frame's
            // measured edge. Keep the value clear of that frame in every row.
            float valueShift = Mathf.Max(40f, valueSpan.y - safeRight);
            if (valueShift > 0f) Move(value.rectTransform, new Vector2(-valueShift, 0f));
            var label = row.fixedNextText;
            if (Shown(label))
            {
                float overlap = TextSpan(frame, label).y + 12f - (valueSpan.x - valueShift);
                if (overlap > 0f) Move(label.rectTransform, new Vector2(-overlap, 0f));
            }
        }
#endif

#if FF5_BUILD
        // the roster row's ABP texts, by member name (their spelling differs between FF V's view classes)
        static readonly string[] AbpTexts = { "fixedAbpText", "fixedABPText", "currentAbpText", "currentABPText",
            "separateAbpText", "separationABPText", "maxAbpText", "maxABPText" };

        static IEnumerable<Text> RowTexts(StatusWindowContentViewBase row, string[] names)
        {
            var seen = new HashSet<IntPtr>();
            foreach (var name in names)
            {
                var property = HarmonyLib.AccessTools.Property(row.GetType(), name);
                if (property?.GetValue(row) is Text text && text != null && seen.Add(text.Pointer)) yield return text;
            }
        }
#endif

        sealed class CommandRail
        {
            const float TextInset = 30f, RowInset = 20f;
            readonly RectTransform panel;
            readonly CommandMenuController controller;
            readonly FieldRail style;
            readonly float x, top, width, height, gap;
            CommandMenuContentView[] original = Array.Empty<CommandMenuContentView>();
            CommandMenuContentView[] ordered = Array.Empty<CommandMenuContentView>();
            CommandRow[] rows = Array.Empty<CommandRow>();
            RectTransform mainFrame, jobsFrame;
            int jobs, framedJobs, framedCount;
            GameObject contentsGroup;
            LayoutGroup contentsLayout;
            bool ownsContentsLayout;

            internal CommandRail(RectTransform panel, CommandMenuController controller, FieldRail style,
                float width, float height, float extraWidth, float gap)
            {
                this.panel = panel;
                this.controller = controller;
                this.style = style;
                this.width = width;
                this.height = height;
                this.gap = gap;
                x = panel.rect.center.x + extraWidth / 2f;
                top = panel.rect.yMax;
            }

            internal void Refresh()
            {
                var contents = controller == null ? null : controller.contents;
                if (!Matches(contents, ordered))
                {
                    foreach (var row in rows) row.Restore();
                    Bind(contents);
                }

                // Native row transforms may be reset while returning from a submenu. Place the
                // current rows from the rail bounds so it works before or after a native rebuild.
                OwnContentsLayout();
                EnsureFrames();
                if (rows.Length == 0) return;
                float intervals = height - 2f * RowInset;
                if (jobs > 0) intervals -= 2f * RowInset + gap;
                float step = intervals / rows.Length;
                for (int i = 0; i < rows.Length; i++)
                {
                    float y = top - RowInset - (i + .5f) * step;
                    if (jobs > 0 && i >= jobs) y -= 2f * RowInset + gap;
                    rows[i].Place(panel, new Vector2(x - width / 2f + TextInset, y));
                }
            }

            void Bind(Il2CppSystem.Collections.Generic.List<CommandMenuContentView> contents)
            {
                original = new CommandMenuContentView[contents?.Count ?? 0];
                for (int i = 0; i < original.Length; i++) original[i] = contents[i];
                jobs = style == FieldRail.Jobs ? original.Count(IsJobCommand) : 0;
                if (jobs == original.Length) jobs = 0;
                ordered = jobs > 0 ? original.Where(IsJobCommand).Concat(original.Where(v => !IsJobCommand(v))).ToArray() : original;
                if (jobs > 0 && !Matches(contents, ordered)) Reorder(contents, ordered);
                rows = ordered.Select(view => new CommandRow(view)).ToArray();
            }

            static bool IsJobCommand(CommandMenuContentView row) => row?.Data?.Id is MenuCommandId.Job or MenuCommandId.Ability;

            static bool Matches(Il2CppSystem.Collections.Generic.List<CommandMenuContentView> current, CommandMenuContentView[] snapshot)
            {
                if ((current?.Count ?? 0) != snapshot.Length) return false;
                for (int i = 0; i < snapshot.Length; i++)
                    if (current[i] != snapshot[i]) return false;
                return true;
            }

            void Reorder(Il2CppSystem.Collections.Generic.List<CommandMenuContentView> contents, CommandMenuContentView[] order)
            {
                var selection = order.FirstOrDefault(view => view != null && view.isFocus)?.Data;
                for (int i = 0; i < order.Length; i++) contents[i] = order[i];
                if (selection != null) controller.SetFocus(selection.Id);
            }

            void OwnContentsLayout()
            {
                var view = controller == null ? null : controller.commandMenuView;
                var group = view == null ? null : view.ContentsParent;
                if (contentsGroup != group)
                {
                    RestoreContentsLayout();
                    contentsGroup = group;
                    contentsLayout = group == null ? null : group.GetComponent<LayoutGroup>();
                }
                if (contentsLayout == null || !contentsLayout.enabled) return;
                LayoutRebuilder.ForceRebuildLayoutImmediate(Rect(contentsLayout.transform));
                contentsLayout.enabled = false;
                ownsContentsLayout = true;
            }

            void RestoreContentsLayout()
            {
                if (ownsContentsLayout && contentsLayout != null)
                {
                    contentsLayout.enabled = true;
                    LayoutRebuilder.MarkLayoutForRebuild(Rect(contentsLayout.transform));
                }
                ownsContentsLayout = false;
            }

            void EnsureFrames()
            {
                int splitCount = jobs == 0 ? 0 : rows.Length;
                if (mainFrame != null && framedJobs == jobs && framedCount == splitCount) return;
                RemoveFrame(mainFrame);
                RemoveFrame(jobsFrame);
                jobsFrame = null;
                framedJobs = jobs;
                framedCount = splitCount;
                float mainTop = top;
                float mainHeight = height;
                if (jobs > 0)
                {
                    float jobHeight = 2f * RowInset + jobs * (height - 4f * RowInset - gap) / rows.Length;
                    jobsFrame = AddFrame(panel, new Vector2(x, top - jobHeight / 2f),
                        new Vector2(width, jobHeight), "Job and ability", restore: false);
                    mainTop -= jobHeight + gap;
                    mainHeight -= jobHeight + gap;
                }
                mainFrame = AddFrame(panel, new Vector2(x, mainTop - mainHeight / 2f),
                    new Vector2(width, mainHeight), "Menu commands", restore: false);
            }

            // the windows drawn for the rail (one, or the job window above the commands)
            internal List<RectTransform> Frames()
            {
                var frames = new List<RectTransform>();
                if (jobsFrame != null) frames.Add(jobsFrame);
                if (mainFrame != null) frames.Add(mainFrame);
                return frames;
            }

            internal void Restore()
            {
                foreach (var row in rows) row.Restore();
                var contents = controller == null ? null : controller.contents;
                if (jobs > 0 && Matches(contents, ordered) && !Matches(contents, original)) Reorder(contents, original);
                RestoreContentsLayout();
                RemoveFrame(mainFrame);
                RemoveFrame(jobsFrame);
            }

            internal string Describe()
            {
                bool inside = true, distinct = true;
                float previous = float.PositiveInfinity;
                foreach (var row in rows)
                {
                    var at = row.LabelPosition(panel);
                    inside &= at.x > x - width / 2f && at.x < x + width / 2f && at.y < top && at.y > top - height;
                    distinct &= at.y < previous - .5f;
                    previous = at.y;
                }
                var selected = ordered.FirstOrDefault(view => view != null && view.isFocus)?.Data?.Id;
                return $"; rail rows {rows.Length}; rail inside {inside}; rail distinct {distinct}; rail focus {selected}; rail last {ordered.LastOrDefault()?.Data?.Id}";
            }
        }

        sealed class CommandRow
        {
            readonly RectTransform row, label;
            Vector2 original, applied;
            bool placed;

            internal CommandRow(CommandMenuContentView view)
            {
                if (view == null) return;
                row = Rect(view.transform);
                label = view.NameText?.rectTransform ?? row;
            }

            internal Vector2 LabelPosition(RectTransform panel) => label == null ? Vector2.zero : panel.InverseTransformPoint(
                label.TransformPoint(new Vector2(label.rect.xMin, label.rect.center.y)));

            internal void Place(RectTransform panel, Vector2 position)
            {
                if (row == null) return;
                var current = row.anchoredPosition;
                if (!placed || !Mathf.Approximately(current.x, applied.x)) original.x = current.x;
                if (!placed || !Mathf.Approximately(current.y, applied.y)) original.y = current.y;
                var shift = position - LabelPosition(panel);
                if (shift.sqrMagnitude < .001f) return;
                applied = current + (Vector2)row.parent.InverseTransformVector(panel.TransformVector(shift));
                row.anchoredPosition = applied;
                placed = true;
            }

            internal void Restore()
            {
                if (!placed || row == null) return;
                var current = row.anchoredPosition;
                if (Mathf.Approximately(current.x, applied.x)) current.x = original.x;
                if (Mathf.Approximately(current.y, applied.y)) current.y = original.y;
                row.anchoredPosition = current;
                placed = false;
            }
        }

        static void AlignSummaryRow(RectTransform summary, string name, float y, float right, float width)
        {
            const float inset = 24f;
            const float gap = 12f;
            var row = Find(summary, name);
            if (row == null) return;
            var oldCenter = summary.InverseTransformPoint(row.TransformPoint(row.rect.center));
            Move(row, new Vector2(0, y - oldCenter.y));
            var valueParts = new List<RectTransform>();
            var label = Find(row, "TimeText");
            float valueLeft = float.PositiveInfinity, valueRight = float.NegativeInfinity;
            foreach (var text in row.GetComponentsInChildren<Text>(true))
            {
                if (!text.name.StartsWith("UserTimeText", StringComparison.Ordinal)) continue;
                var rect = text.rectTransform;
                valueParts.Add(rect);
                valueLeft = Mathf.Min(valueLeft, SummaryX(summary, rect, rect.rect.xMin));
                valueRight = Mathf.Max(valueRight, SummaryX(summary, rect, rect.rect.xMax));
            }

            float targetRight = right - inset;
            float targetLeft = right - width + inset;
            if (valueParts.Count > 0)
            {
                float shift = targetRight - valueRight;
                // Keep the clock's hour, separator and minute fields together.
                foreach (var value in valueParts) MoveSummaryText(summary, value, shift);
                targetRight = valueLeft + shift - gap;
            }
            if (label == null) return;
            float labelWidth = Mathf.Max(1f, targetRight - targetLeft);
            var labelSize = label.InverseTransformVector(summary.TransformVector(new Vector3(labelWidth, 0)));
            SetWidth(label, labelSize.x);
            MoveSummaryText(summary, label, targetLeft - SummaryX(summary, label, label.rect.xMin));
        }

        // The game's rows hold their letters off their middle (the time low, the gil high), which shows in a window of one line.
        static void CenterLetters(RectTransform summary, string name, float y)
        {
            var row = Find(summary, name);
            var text = Find(row, "TimeText")?.GetComponent<Text>();
            if (text == null || string.IsNullOrEmpty(text.text)) return;
            var made = text.cachedTextGenerator;
            made.PopulateWithErrors(text.text, text.GetGenerationSettings(text.rectTransform.rect.size), text.gameObject);
            var verts = made.GetVerticesArray();
            float low = float.PositiveInfinity, high = float.NegativeInfinity;
            for (int i = 0; i + 3 < (verts?.Length ?? 0); i += 4)
            {
                float top = verts[i].position.y, bottom = verts[i + 2].position.y;
                if (top == bottom) continue;
                low = Mathf.Min(low, Mathf.Min(top, bottom));
                high = Mathf.Max(high, Mathf.Max(top, bottom));
            }
            if (high <= low) return;
            var middle = text.rectTransform.TransformPoint(new Vector3(0f, (low + high) / 2f / text.pixelsPerUnit));
            Move(row, row.parent.InverseTransformVector(summary.TransformVector(new Vector3(0f, y - summary.InverseTransformPoint(middle).y))));
        }

        static float SummaryX(RectTransform summary, RectTransform child, float x) =>
            summary.InverseTransformPoint(child.TransformPoint(new Vector3(x, 0))).x;

        static void MoveSummaryText(RectTransform summary, RectTransform text, float x) =>
            Move(text, text.parent.InverseTransformVector(summary.TransformVector(new Vector3(x, 0))));

        static float CenterWidePage(RectTransform panel)
        {
            float rail = RailWidth();
            Move(panel, new Vector2(-rail / 2f, 0));
            HideNavigation(camp.mainManuView.CommandMenuParent);
            HideNavigation(Find(camp.transform, "PlayInfoParent")?.gameObject);
            return panel.rect.width + rail;
        }

        // The tabs' popups (Sort's list) open downwards over the strip the description moved into; the PR draws the
        // description after the tabs, so it covered them. The description goes just before the tabs' group instead.
        static void DrawBefore(RectTransform node, RectTransform other)
        {
            var parent = node.parent;
            Transform group = other;
            while (group != null && group.parent != parent) group = group.parent;
            if (group == null || parent == null) return;
            int from = node.GetSiblingIndex(), to = group.GetSiblingIndex();
            if (from < to) return;
            node.SetSiblingIndex(to);
            undo.Add(() => { if (node != null && node.parent == parent) node.SetSiblingIndex(from); });
        }

        static void HideNavigation(GameObject group)
        {
            if (group == null) return;
            var visibility = group.GetComponent<CanvasGroup>();
            if (visibility == null)
            {
                visibility = group.AddComponent<CanvasGroup>();
                undo.Add(() =>
                {
                    if (visibility == null) return;
                    visibility.alpha = 1;
                    visibility.blocksRaycasts = true;
                    UnityEngine.Object.Destroy(visibility);
                });
            }
            else
            {
                var alpha = visibility.alpha;
                var raycasts = visibility.blocksRaycasts;
                undo.Add(() =>
                {
                    if (visibility == null) return;
                    visibility.alpha = alpha;
                    visibility.blocksRaycasts = raycasts;
                });
            }
            visibility.alpha = 0;
            visibility.blocksRaycasts = false;
        }

        static void Items(RectTransform panel, FieldTheme theme)
        {
            float width = CenterWidePage(panel);
            var tabs = Find(panel, "root/menu_window");
            var list = Find(panel, "root/list_window");
            if (list == null) list = Find(panel, "root/root/list_window");
            if (tabs == null) tabs = Find(panel, "root/root/menu_window");
            // The menu row is in a separate group in the FF VI keyboard prefab.
            if (tabs == null || list == null)
                foreach (var rect in panel.GetComponentsInChildren<RectTransform>(true))
                {
                    if (tabs == null && rect.name == "menu_window") tabs = rect;
                    if (list == null && rect.name == "list_window") list = rect;
                }
            var details = Find(panel, "description_window");
            if (tabs == null || list == null || details == null) return;

            // The description becomes a narrow strip between the actions and the inventory.
            float detailHeight = details.rect.height;
            if (theme.DescriptionAboveItems)
            {
                Move(details, new Vector2(0, list.rect.height));
                var inventoryShift = new Vector2(0, -detailHeight);
                Move(list, inventoryShift);
                // The equipment details replace the list while the description stays visible.
                Move(Find(list.parent, "equipment_window"), inventoryShift);
                DrawBefore(details, tabs);
            }
            HideFrame(list.Find("window"));
            HideFrame(details.Find("window"));
            var dimmer = details.Find("filter")?.GetComponent<Image>();
            if (dimmer != null) HideImage(dimmer);
            // (the tab row's own windows only: the Sort list opens inside it and keeps its window, which the
            // interface style frames like the others)
            foreach (var frame in tabs.GetComponentsInChildren<Image>(true))
                if (IsFrame(frame) && !IsPopupWindow(frame.transform.parent)) HideImage(frame);

            var titleSource = tabs.GetComponentInChildren<Text>();
            float headerHeight = tabs.rect.height - 4f;
            if (theme.SplitItemHeader)
            {
                float labelWidth = width * .17f;
                float titleX = tabs.rect.center.x - (width - labelWidth) / 2f;
                AddTitle(tabs, new Vector2(titleX, tabs.rect.center.y), new Vector2(labelWidth, headerHeight), "Items", titleSource, Color.white);
                AddFrame(tabs, tabs.rect.center + new Vector2((labelWidth + 4f) / 2f, 0),
                    new Vector2(width - labelWidth - 4f, headerHeight), "Inventory actions");
            }
            else
            {
                var tabsFrame = AddFrame(tabs, tabs.rect.center, new Vector2(width, headerHeight), "Inventory tabs");
                Title(tabsFrame, false, "Items", titleSource);
            }
            AddFrame(details, details.rect.center, new Vector2(width, detailHeight - 4), "Item description");
            AddFrame(list, list.rect.center, new Vector2(width, list.rect.height - 4), "Inventory list");
        }

        // The SNES submenus fill the screen: no command list beside them. Every other PR page gets the same treatment,
        // found by its prefab name, so a game's extra pages (FF V's Job and Abilities, FF VI's Abilities) need no code.
        static readonly (string Clone, string Name)[] Pages =
        {
            ("equipment_info(Clone)", "Equip"), ("status_details(Clone)", "Status"), ("ability_info(Clone)", "Magic"),
            ("save_info(Clone)", "Save"), ("job_change(Clone)", "Job"), ("ability_change(Clone)", "Abilities"),
            ("ability_set(Clone)", "Abilities"), ("job_info(Clone)", "Job"), ("ability_equip(Clone)", "Abilities"),
        };
        static RectTransform pagePanel;
        static float pageExtra;
        static string pageTitle, pageTitleText;
        static readonly List<RectTransform> stretched = new List<RectTransform>();
        static Spot[] pageSpec;
        static readonly HashSet<string> arranged = new HashSet<string>();

        static void Page(RectTransform panel, FieldTheme theme)
        {
            pagePanel = panel;
            pageExtra = CenterWidePage(panel) - panel.rect.width;
            pageTitle = theme.Titles != null && theme.Titles.TryGetValue(screen, out var side) ? side : null;
            pageSpec = theme.Arrangement != null && Arrangements.TryGetValue(theme.Arrangement + "/" + screen, out var spec) ? spec : null;
            pageTitleText = theme.TitleNames != null && theme.TitleNames.TryGetValue(screen, out var text) ? text : screen;
            // a spec that draws its own tab places it as the SNES does, over the corner
            if (pageSpec != null && Array.Exists(pageSpec, s => s.Kind == Kind.Tab)) pageTitle = null;
            Arrange();
            StretchWindows();
            if (pageTitle != null) PageTitle(panel, pageTitle, pageTitleText);
        }

        // A window on the page's left or right edge reaches out to the screen edge; the content stays where it is,
        // so the native cursor, hit areas and values are untouched. Windows that open later are picked up too.
        static void StretchWindows()
        {
            var panel = pagePanel;
            if (panel == null || pageExtra <= 1f) return;
            float half = pageExtra / 2f, slack = 14f;
            var area = panel.rect;
            foreach (var node in panel.GetComponentsInChildren<RectTransform>(false))
            {
                if (node == null || node.name != "window" || !HasFrame(node)) continue;
                if (stretched.Contains(node) || Inside(node, panel)) continue;
                var min = panel.InverseTransformPoint(node.TransformPoint(new Vector3(node.rect.xMin, node.rect.yMin)));
                var max = panel.InverseTransformPoint(node.TransformPoint(new Vector3(node.rect.xMax, node.rect.yMax)));
                bool left = Mathf.Abs(min.x - area.xMin) < slack, right = Mathf.Abs(max.x - area.xMax) < slack;
                // the top row leaves the tab's corner free, as the SNES windows sit beside their tab
                if (pageTitle != null && max.y > area.yMax - TitleHeight - slack)
                {
                    if (pageTitle == "left") left = false;
                    else right = false;
                }
                stretched.Add(node);
                if (!left && !right) continue;
                var parent = node.parent;
                float scale = parent == null || parent.lossyScale.x == 0 ? 1f : panel.lossyScale.x / parent.lossyScale.x;
                float l = left ? half * scale : 0f, r = right ? half * scale : 0f;
                // overlays the size of the window (the description's dimmer) follow it
                var twins = new List<RectTransform>();
                Vector3 center = node.TransformPoint(node.rect.center);
                for (int i = 0; parent != null && i < parent.childCount; i++)
                {
                    var twin = Rect(parent.GetChild(i));
                    if (twin == null || twin == node || twin.GetComponent<Image>() == null) continue;
                    if ((twin.rect.size - node.rect.size).sqrMagnitude < 9f &&
                        (parent.InverseTransformPoint(twin.TransformPoint(twin.rect.center)) - parent.InverseTransformPoint(center)).sqrMagnitude < 9f)
                        twins.Add(twin);
                }
                Widen(node, l, r);
                foreach (var twin in twins) Widen(twin, l, r);
                FollowWindow(node);
            }
        }

        // A window that opens later (FF VI's Magic Acquired panel, a list for a slot) reaches the screen edge on the
        // frame it shows, not at the next periodic pass (it used to open at its own width and then widen). The page's
        // windows are listed when the page's tree changes; each frame only asks whether one has come on.
        static readonly List<RectTransform> windowWatch = new List<RectTransform>();
        static readonly HashSet<RectTransform> windowSeen = new HashSet<RectTransform>();
        static int windowWatchTree;
        static RectTransform windowWatchPanel;

        static void WatchWindows()
        {
            var panel = pagePanel;
            if (panel == null || pageExtra <= 1f) return;
            int size = TreeSize(panel);
            if (panel != windowWatchPanel || size != windowWatchTree || Time.frameCount % 15 == 7)
            {
                if (panel != windowWatchPanel) windowSeen.Clear();
                windowWatchPanel = panel;
                windowWatchTree = size;
                windowWatch.Clear();
                foreach (var node in panel.GetComponentsInChildren<RectTransform>(true))
                    if (node != null && node.name == "window" && !stretched.Contains(node) && !windowSeen.Contains(node)) windowWatch.Add(node);
            }
            bool opened = false;
            foreach (var node in windowWatch)
                if (node != null && node.gameObject.activeInHierarchy && windowSeen.Add(node) && !stretched.Contains(node)) opened = true;
            if (!opened) return;
            Canvas.ForceUpdateCanvases();
            StretchWindows();
        }

        static void Widen(RectTransform node, float left, float right)
        {
            var offsetMin = node.offsetMin;
            var offsetMax = node.offsetMax;
            undo.Add(() => { if (node != null) { node.offsetMin = offsetMin; node.offsetMax = offsetMax; } });
            node.offsetMin = offsetMin - new Vector2(left, 0f);
            node.offsetMax = offsetMax + new Vector2(right, 0f);
        }

        // a frame drawn by this window itself, not by a window nested in it
        static bool HasFrame(RectTransform node)
        {
            if (IsFrame(node.GetComponent<Image>())) return true;
            for (int i = 0; i < node.childCount; i++)
                if (IsFrame(node.GetChild(i).GetComponent<Image>())) return true;
            return false;
        }

        static bool Inside(Transform node, Transform panel)
        {
            for (var up = node.parent; up != null && up != panel; up = up.parent)
                foreach (var done in stretched)
                    if (done == up) return true;
            return false;
        }

        const float TitleHeight = 70f;

        // the SNES page tab: a small window on the top edge, left or right
        static void PageTitle(RectTransform panel, string side, string text)
        {
            // as tall as the top row beside it (the Equip command bar, the Status sheet's header), as wide as the freed corner
            float top = float.MinValue, row = TitleHeight;
            foreach (var node in stretched)
            {
                if (node == null) continue;
                float y = panel.InverseTransformPoint(node.TransformPoint(new Vector3(0, node.rect.yMax))).y;
                if (y > top) { top = y; row = node.rect.height * (node.lossyScale.y / panel.lossyScale.y); }
            }
            if (top == float.MinValue) top = panel.rect.yMax;
            var size = new Vector2(Mathf.Min(250f, pageExtra / 2f - 6f), Mathf.Clamp(row, TitleHeight, 104f));
            float x = side == "left" ? panel.rect.xMin - pageExtra / 2f + size.x / 2f : panel.rect.xMax + pageExtra / 2f - size.x / 2f;
            AddTitle(panel, new Vector2(x, top - size.y / 2f), size, text, panel.GetComponentInChildren<Text>(), Color.white);
        }

        static void Config(RectTransform panel, FieldTheme theme)
        {
            float width = CenterWidePage(panel);
            var sheet = Find(panel, "top_root");
            if (sheet == null) return;
            var list = sheet.Find("contents_root/command_list_root");
            var help = sheet.Find("description_root");
            HideFrame(list?.Find("window"));
            HideFrame(help?.Find("window"));
            var frame = AddFrame(sheet, sheet.rect.center, new Vector2(width, sheet.rect.height), "Configuration sheet");
            var source = sheet.GetComponentInChildren<Text>();
            switch (theme.ConfigurationHeader)
            {
                case ConfigHeader.Centered:
                    // The sheet background sits behind the native controls. Give the title its own top layer.
                    Vector2 center = sheet.InverseTransformPoint(frame.TransformPoint(new Vector2(0, frame.rect.yMax)));
                    AddTitle(sheet, center, new Vector2(width * .55f, 84), "Configuration", source, Color.white);
                    AlignConfigUpArrow(panel);
                    break;
                case ConfigHeader.Corner:
                    AddTitle(frame, new Vector2(frame.rect.xMax - width * .115f, frame.rect.yMax - 6),
                        new Vector2(width * .25f, 78), "Config", source, Color.white);
                    break;
                default:
                    Title(frame, true, "Config", source);
                    break;
            }

            var rows = list?.GetComponentInChildren<VerticalLayoutGroup>();
            if (rows != null && rows.spacing > 24f)
            {
                float spacing = rows.spacing;
                undo.Add(() =>
                {
                    if (rows == null) return;
                    rows.spacing = spacing;
                    LayoutRebuilder.MarkLayoutForRebuild(Rect(rows.transform));
                });
                rows.spacing = 24f;
                LayoutRebuilder.MarkLayoutForRebuild(Rect(rows.transform));
            }
        }

        static void AlignConfigUpArrow(RectTransform panel)
        {
            var configs = panel.GetComponentsInChildren<Last.UI.KeyInput.ConfigActualDetailsControllerBase>(true);
            var config = configs.Length == 0 ? null : configs[0];
            var arrow = Rect(config?.UpperArrowAnimator?.transform);
            var scrollbar = Rect(config?.customScrollView?.ScrollRect?.verticalScrollbar?.transform);
            var parent = Rect(arrow?.parent);
            if (parent == null || scrollbar == null || parent.rect.width <= 0) return;

            // The native clip animates anchoredPosition, so shift its horizontal anchor instead.
            float x = parent.InverseTransformPoint(scrollbar.TransformPoint(scrollbar.rect.center)).x;
            float anchorX = (x - parent.rect.xMin) / parent.rect.width;
            var min = arrow.anchorMin;
            var max = arrow.anchorMax;
            undo.Add(() =>
            {
                if (arrow == null) return;
                arrow.anchorMin = min;
                arrow.anchorMax = max;
            });
            arrow.anchorMin = new Vector2(anchorX, min.y);
            arrow.anchorMax = new Vector2(anchorX, max.y);
        }

        static void Title(RectTransform frame, bool right, string value, Text source)
        {
            AddTitle(frame, new Vector2(right ? frame.rect.xMax - 95 : frame.rect.xMin + 95, frame.rect.yMax - 45),
                new Vector2(160, 65), value, source, new Color(.55f, .95f, .98f));
        }

        static void AddTitle(RectTransform parent, Vector2 center, Vector2 size, string value, Text source, Color color)
        {
            var badge = AddFrame(parent, center, size, value + " title", front: true);
            var go = new GameObject("Title");
            go.layer = badge.gameObject.layer;
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(badge, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            // inside the frame's border
            rect.offsetMin = new Vector2(14f, 0f);
            rect.offsetMax = new Vector2(-14f, 0f);
            var text = go.AddComponent<Text>();
            text.font = RetroMenuFonts.NativeFont(source);
            text.fontSize = 34;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            text.color = color;
            text.text = value;
            // one line, inside the border: a title too wide for its box takes a smaller size
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            FitTitle(text, size.x - 32f, 34);
        }

        // A title is sized for the face it is drawn in: the menu font option swaps a pixel face in after the title is
        // made, and a pixel face is wider at the same size ("Config" ran out of its tab under FF VI's SNES font).
        // Titles are kept and fitted again whenever their face changes.
        sealed class FittedTitle { internal Text Text; internal float Room; internal int Size; internal Font Font; }
        static readonly List<FittedTitle> fittedTitles = new List<FittedTitle>();

        static void FitTitle(Text text, float room, int size)
        {
            var entry = new FittedTitle { Text = text, Room = room, Size = size };
            fittedTitles.Add(entry);
            // sized now for the face it is about to get, so not even its first frame overflows
            var own = text.font;
            var shown = RetroMenuFonts.Face;
            if (shown != null && shown != own) text.font = shown;
            Fit(entry);
            if (text.font != own) text.font = own;
            entry.Font = shown ?? own;
        }

        static void Fit(FittedTitle entry)
        {
            var text = entry.Text;
            int size = entry.Size;
            // (with best fit on, as the pixel faces set it, the largest size is what counts)
            void Set(int value) { text.fontSize = value; if (text.resizeTextForBestFit) text.resizeTextMaxSize = value; }
            Set(size);
            while (size > 14 && text.preferredWidth > entry.Room) Set(size -= 2);
        }

        static void FitTitles()
        {
            for (int i = fittedTitles.Count - 1; i >= 0; i--)
            {
                var entry = fittedTitles[i];
                if (entry.Text == null) { fittedTitles.RemoveAt(i); continue; }
                var font = entry.Text.font;
                if (font == entry.Font) continue;
                entry.Font = font;
                Fit(entry);
            }
        }
        static void Move(RectTransform rect, Vector2 shift)
        {
            if (rect == null) return;
            var before = rect.anchoredPosition;
            undo.Add(() => { if (rect != null) rect.anchoredPosition = before; });
            rect.anchoredPosition = before + shift;
        }

        static void HideFrame(Transform root)
        {
            if (root == null) return;
            foreach (var image in root.GetComponentsInChildren<Image>(true))
                if (IsFrame(image)) HideImage(image);
        }

        static void BringInFront(Transform front, Transform back)
        {
            if (front == null || back == null || front.parent != back.parent) return;
            int index = front.GetSiblingIndex();
            int behind = back.GetSiblingIndex();
            if (index >= behind) return;
            undo.Add(() => { if (front != null) front.SetSiblingIndex(index); });
            front.SetSiblingIndex(behind);
        }

        static bool IsFrame(Image image) => image != null && BattleWindowStyle.IsWindowSprite(image.sprite);

        // a popup's window (the Sort list's): its fill is the PR's popup sprite
        static bool IsPopupWindow(Transform window)
        {
            if (window == null) return false;
            for (int i = 0; i < window.childCount; i++)
            {
                var image = window.GetChild(i).GetComponent<Image>();
                var sprite = image == null ? null : BattleWindowStyle.NativeSprite(image);
                if (sprite != null && sprite.name == "UI_Common_WindowFrame03") return true;
            }
            return false;
        }

#if FF1_BUILD
        // FF I's box with the four crystals stands where these layouts put the time and gil boxes, and showed between them.
        // The game fills it in on its own time, so it is made unseen as a whole; the PR's own menu gets it back.
        static void HideCrystals(Transform box)
        {
            if (box == null) return;
            var group = box.GetComponent<CanvasGroup>();
            if (group == null) group = box.gameObject.AddComponent<CanvasGroup>();
            undo.Add(() => { if (group != null) group.alpha = 1f; });
            group.alpha = 0f;
        }
#endif

        static void HideImage(Image image)
        {
            if (!image.enabled) return;
            undo.Add(() => { if (image != null) image.enabled = true; });
            image.enabled = false;
        }

        static RectTransform AddFrame(RectTransform parent, Vector2 center, Vector2 size, string name, bool front = false, bool restore = true)
        {
            var go = new GameObject("Battle Options · " + name);
            go.layer = parent.gameObject.layer;
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            go.AddComponent<LayoutElement>().ignoreLayout = true;
            if (!front) rect.SetAsFirstSibling();
            rect.anchorMin = rect.anchorMax = parent.pivot;
            rect.anchoredPosition = center;
            rect.sizeDelta = size;
            BattleWindowStyle.DrawFrame(rect);
            if (restore) undo.Add(() => RemoveFrame(rect));
            return rect;
        }

        // an empty part of the menu that moves with it
        static RectTransform AddPlace(RectTransform parent, Vector2 center, Vector2 size)
        {
            var go = new GameObject("Battle Options · Guest window");
            go.layer = parent.gameObject.layer;
            var rect = go.AddComponent<RectTransform>();
            rect.SetParent(parent, false);
            go.AddComponent<LayoutElement>().ignoreLayout = true;
            rect.anchorMin = rect.anchorMax = parent.pivot;
            rect.anchoredPosition = center;
            rect.sizeDelta = size;
            undo.Add(() => { if (guestPlace == rect) guestPlace = null; RemoveFrame(rect); });
            return rect;
        }

        static void RemoveFrame(RectTransform frame)
        {
            if (frame == null) return;
            var go = frame.gameObject;
            go.SetActive(false);
            UnityEngine.Object.Destroy(go);
        }

        static bool keepClose; // TryCamp: a page's close plays on over the main menu's new layout

        static void Restore()
        {
            if (!keepClose) EndClose();
            EndTransition();
            pageTab = null;
            RevealAll();
            tabPortrait = null;
            RestoreRosterPortraits();
            commandRail?.Restore();
            commandRail = null;
#if FF6_BUILD
            ClassicRosterRows.Restore();
#endif
            for (int i = undo.Count - 1; i >= 0; i--) undo[i]();
            undo.Clear();
            hiddenHints.Clear();
            hintSweep = 0;
            stretched.Clear();
            windowSeen.Clear();
            windowWatchPanel = null;
            arranged.Clear();
            settling.Clear();
            overlays.Clear();
            kept.Clear();
            arrangePending = false;
            pageSpec = null;
            pagePanel = null;
            pageTitle = null;
            pageExtra = 0f;
            owner = null;
            screen = null;
            command = enemy = party = null;
            compactCommand = false;
            battleAnchor = null;
            enemyContent = null;
            battleInfo = null;
        }

        internal static void Reset() => Restore();

        internal static string Status() => screen != "Classic Split"
            ? $"layout {screen ?? "default"}{commandRail?.Describe()}"
            : $"layout {screen}; battle menu {battleInfo.stateMachine?.Current}; " +
              $"commands in front {CommandsFront}; enemy list {(CoversEnemy ? "covered" : "clear")}; " +
              $"window animators snapped {snappedAnimators}; panels aligned {(command != null && enemy != null && Vector3.Distance(command.TransformPoint(command.rect.center), enemy.TransformPoint(enemy.rect.center)) < .05f)}; command placement {placement}";
    }
}
