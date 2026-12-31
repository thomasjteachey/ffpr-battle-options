using System;
using System.Collections.Generic;
using System.Text;
using HarmonyLib;
using Last.Data.Master;
using Last.Entity.Field;
using Last.Management;
using Last.Map;
using PrKit;
using UnityEngine;

namespace BattleOptions
{
    // Party Followers: the rest of the party walks behind the leader on the field, one tile apart.
    //
    // The followers are field characters of our own, made with the game's MapManager.CreateNonPlayer (what it
    // makes its own cutscene copies of the party with). They are in none of the lists that scripts, collisions,
    // talking or encounters read, so nothing in the game can meet one; the only list they join is the one that
    // places every visible sprite (FieldController.locationUpdateTargetEntityList).
    // The game's own copies (residentPartyEntityList, one per party slot) aren't used for this: every script,
    // a chat or a chest too, takes and hides them (Integrator.InitializePlayerPuppetEntities). They are read for
    // each member's current art (AssetStructure: jobs, toad, imp ... as the game keeps them).
    //
    // The trail is the leader's own steps. A step is a tile; while the leader is t of the way through step k,
    // follower i is t of the way through step k - i, with that step's walk, so all of them move the same whole
    // pixels each frame (SmoothWalk). After a warp or a new map there are no steps: the party stands on the
    // leader's tile, hidden behind them, and files out as they walk.
    class PartyFollowers : Feature
    {
        internal static bool Offered => true;   // all six games
        internal static bool Wanted => Offered && Settings.PartyFollowers?.Value == true;

        sealed class Step
        {
            public Vector3 From, To;
            public int Layer, EndLayer;   // the leader's layer in the step and after it (stairs, bridges)
            public string Key;            // the walk the leader played
            public Vector2 Dir => new Vector2(Math.Sign(Mathf.Round(To.x - From.x)), Math.Sign(Mathf.Round(To.y - From.y)));
        }

        sealed class Follower
        {
            public FieldNonPlayer Entity;
            public IntPtr Asset;          // the art it wears
            public int Slot = -1;         // its party slot (-1: nobody)
            public string Key;            // the walk it plays, null while it stands
            public Step Walking;          // the step it plays that walk for
            public Vector2 Facing;
            public int Layer = -1;
            public bool Shown;
#if FF6_BUILD
            public BirdViewPuppet Puppet; // its place in the tilted world map's view
            public bool Tilted;
#endif
        }

        static readonly List<Step> steps = new List<Step>();
        static readonly List<Follower> followers = new List<Follower>();
        static Vector3 home;              // where the trail began: the party's place before its first step
        static int homeLayer;
        static Vector2 homeFacing;
        static bool haveHome;
        static Vector3 seenFrom, seenTo;
        static IntPtr field;              // the FieldController the followers belong to
        static int map = -1;
        static bool dressed;              // the followers match the party (false: a new map, a script, or the party changed)
        static int count;                 // followers with a party member
        static string why = "not started";
        static int madeCount, resets, scripts;

        const float Tile = 16f;

        // --- the leader's update (SmoothWalk has the hook: a second patch of that method is refused) ----------

        internal static void AfterLeader(FieldPlayer player)
        {
            if (!Wanted) { if (followers.Count > 0) Drop("off"); return; }
            try { Follow(player); }
            catch (Exception e) { Hooks.WarnOnce("party followers", e); HideAll("error"); }
        }

        static void Follow(FieldPlayer player)
        {
            var fc = FieldMaps.Controller;
            if (fc == null || player == null) return;
            if (inScript) return;
            if (!OnFoot(fc, player, out string not)) { Reset(not); return; }
            if (!Ready(fc)) return;

            var pos = player.transform.localPosition;
            Track(player, pos);
            Line(fc, player, pos);
            why = "following";
        }

        static void Line(FieldController fc, FieldPlayer player, Vector3 pos)
        {
            if (!dressed) dressed = Dress(fc);
            float t = Progress(player, pos);
            for (int i = 0; i < followers.Count; i++) Place(fc, followers[i], i, t, pos);
            Floors(player, pos);
        }

        // --- who is in front ----------------------------------------------------------------------------------
        // The game draws by floor first and by row only within one: a floor is 100 deep (MapUtility.GetOnLayerZOrderByLayer:
        // Upper 149, Ground 249), a row 2 (FieldController.UpdateVisualInstancePosition). So where the line crosses a floor
        // switch (Narshe's stairs, the user's Deck 2026-12-27) whoever is still on the upper floor was drawn over the
        // head of the one a tile below them. Of two that overlap, the lower on the screen is in front: they are drawn
        // at the nearer floor of the two. The leader's own place is the game's: only their sprite moves, until their
        // next update (as SnesMaps.ApplyStepDepth).
        sealed class Drawn
        {
            public Follower Who;   // null: the leader
            public Vector3 At;
            public float Own;
        }

        internal static bool TestRawFloors;   // a test's look at the fault: everyone at their own floor's depth
        const float SpriteHeight = 24f;
        static readonly List<Drawn> drawn = new List<Drawn>();
        static Transform raised;
        static float raisedFrom, raisedTo;

        static bool Overlap(Vector3 front, Vector3 back) =>
            back.y > front.y && back.y - front.y < SpriteHeight && Math.Abs(back.x - front.x) < Tile;

        static void Floors(FieldPlayer player, Vector3 pos)
        {
            RestoreLeader();
            drawn.Clear();
            foreach (var f in followers)
            {
                if (f.Slot < 0 || !f.Shown || f.Entity == null) continue;
                var at = f.Entity.transform.localPosition;
                drawn.Add(new Drawn { Who = f, At = at, Own = at.z });
            }
            if (drawn.Count == 0 || TestRawFloors) return;
            pos.z += SnesMaps.StepDepth;
            drawn.Add(new Drawn { At = pos, Own = pos.z });
            drawn.Sort((a, b) => b.At.y.CompareTo(a.At.y));   // from the back (the top of the screen) to the front
            for (int i = 1; i < drawn.Count; i++)
                for (int j = 0; j < i; j++)
                    if (drawn[j].At.z < drawn[i].At.z && Overlap(drawn[i].At, drawn[j].At)) drawn[i].At.z = drawn[j].At.z;
            foreach (var d in drawn)
            {
                if (d.At.z == d.Own) continue;
                if (d.Who != null) d.Who.Entity.transform.localPosition = d.At;
                else RaiseLeader(player, d.At.z - d.Own);
            }
        }

        static void RaiseLeader(FieldPlayer player, float by)
        {
            var visual = player.SpriteRenderer?.transform.parent;
            if (visual == null || visual == player.transform) return;
            var at = visual.localPosition;
            raisedFrom = at.z;
            at.z += by;
            visual.localPosition = at;
            raisedTo = at.z;
            raised = visual;
        }

        // before the leader's update, and before SnesMaps puts its own step depth back
        internal static void RestoreLeader()
        {
            var visual = raised;
            raised = null;
            if (visual == null) return;
            var at = visual.localPosition;
            if (!Mathf.Approximately(at.z, raisedTo)) return;   // the game has placed it again
            at.z = raisedFrom;
            visual.localPosition = at;
        }

        // for a test: every pair that overlaps is drawn with the lower one in front
        static string Order(FieldPlayer player)
        {
            var all = new List<(string Name, Vector3 At, float Z)>();
            void Add(string name, FieldSpriteEntity e)
            {
                if (e?.SpriteRenderer != null) all.Add((name, e.transform.localPosition, e.SpriteRenderer.transform.position.z));
            }
            Add("leader", player);
            foreach (var f in followers) if (f.Entity != null && f.Shown) Add(f.Entity.gameObject.name, f.Entity);
            var bad = new StringBuilder();
            int pairs = 0;
            foreach (var front in all)
                foreach (var back in all)
                {
                    if (!Overlap(front.At, back.At)) continue;
                    pairs++;
                    if (front.Z >= back.Z) bad.Append($" {back.Name} ({back.Z:0.##}) over {front.Name} ({front.Z:0.##})");
                }
            return $"order {(bad.Length == 0 ? "ok" : "WRONG:" + bad)}, {pairs} overlap{(pairs == 1 ? "" : "s")}, leader raised {(raised != null ? raisedTo - raisedFrom : 0f):0.##}";
        }

        // walking or dashing on their own feet, on a map seen from above
        static bool OnFoot(FieldController fc, FieldPlayer player, out string not)
        {
            int state = (int)player.moveState;   // Walk 0, Dush 1; the rest ride, fly or slide
            not = state != 0 && state != 1 ? $"move state {state}"
#if FF3_BUILD || FF5_BUILD || FF6_BUILD
                : player.IsRiging ? "riding"   // FF I, II and IV have no riders' art: a mount is a move state
#endif
                : (int)fc.MapViewType == 1 ? "bird's-eye view"
                : !player.gameObject.activeInHierarchy ? "leader hidden"
                : null;
            return not == null;
        }

        // the followers' field: made once per FieldController (its map objects' parent keeps them through map changes)
        static bool Ready(FieldController fc)
        {
            if (fc.Pointer != field)
            {
                followers.Clear();   // the old ones went with their field
                field = fc.Pointer;
                map = -1;
            }
            int now = UserDataManager.Instance()?.CurrentMapId ?? 0;
            if (now != map) { map = now; Reset("new map"); dressed = false; }
            var slots = fc.residentPartyEntityList;
            if (slots == null || slots.Count < 2) { why = "no party slots"; return false; }
            for (int i = followers.Count - 1; i >= 0; i--)
                if (followers[i].Entity == null) followers.RemoveAt(i);   // destroyed by the game
            while (followers.Count < slots.Count - 1)
            {
                var e = fc.mapManager?.CreateNonPlayer();
                if (e == null) { why = "no character made"; return false; }
                e.gameObject.name = $"PartyFollower{followers.Count + 1}";
                e.SetResidentCharaZOffset();   // behind the leader on the same row, as the game's own copies
                e.gameObject.SetActive(false);
                followers.Add(new Follower { Entity = e });
                madeCount++;
                dressed = false;
            }
            return true;
        }

        // --- the trail ----------------------------------------------------------------------------------------

        static void Track(FieldPlayer player, Vector3 pos)
        {
            int layer = player.gameObject.layer;
            if (!haveHome) SetHome(player, pos, layer);
            if (player.moveTime > 0f && (player.startPos != seenFrom || player.destPos != seenTo))
            {
                Vector3 from = player.startPos, to = player.destPos;
                seenFrom = from; seenTo = to;
                var last = steps.Count > 0 ? steps[steps.Count - 1].To : home;
                float length = Math.Max(Math.Abs(to.x - from.x), Math.Abs(to.y - from.y));
                if (length < 1f) return;
                if (Flat(from, last) > 1f || length > Tile * 1.5f)
                {
                    // moved without walking there (a warp inside the map), or a slide or jump
                    steps.Clear();
                    SetHome(player, from, layer);
                    resets++;
                }
                steps.Add(new Step { From = from, To = to, Layer = layer, EndLayer = layer });
                if (steps.Count > followers.Count + 2) { home = steps[0].To; homeLayer = steps[0].EndLayer; homeFacing = steps[0].Dir; steps.RemoveAt(0); }
            }
            if (steps.Count == 0)
            {
                if (player.moveTime <= 0f) SetHome(player, pos, layer);   // nobody is out yet: they stand where the leader does
                return;
            }
            var s = steps[steps.Count - 1];
            if (player.moveTime > 0f) s.Key = player.GetCurrentAnimKey() ?? s.Key;
            else if (Flat(pos, s.To) > 1f) { steps.Clear(); SetHome(player, pos, layer); resets++; return; }   // put elsewhere while standing
            s.EndLayer = layer;
        }

        static void SetHome(FieldPlayer player, Vector3 pos, int layer)
        {
            home = pos;
            homeLayer = layer;
            homeFacing = player.GetNormalizedDirectionVector();
            haveHome = true;
        }

        static float Flat(Vector3 a, Vector3 b) => Math.Max(Math.Abs(a.x - b.x), Math.Abs(a.y - b.y));

        // how far the leader is through the latest step, from where they are drawn (whole pixels)
        static float Progress(FieldPlayer player, Vector3 pos)
        {
            if (steps.Count == 0 || player.moveTime <= 0f) return 1f;
            var s = steps[steps.Count - 1];
            float dx = s.To.x - s.From.x, dy = s.To.y - s.From.y;
            float t = Math.Abs(dx) >= Math.Abs(dy) ? (pos.x - s.From.x) / dx : (pos.y - s.From.y) / dy;
            return Math.Clamp(t, 0f, 1f);
        }

        // --- the followers ------------------------------------------------------------------------------------

        // FieldController.ChangeAssetOfPartyPuppet dresses the game's own party copies, and is the one step shared by
        // a new leader on the field (ChangePlayableCharacter), the menu's close and a battle's end
        // (ChangeAssetPartyCharacter) and a map's start (SetPartyCharacterAsset). The leader and the copies' art are
        // set when it returns, so the line changes in the same frame.
        public static void Party_Postfix(FieldController __instance)
        {
            if (!Wanted || followers.Count == 0) return;
            dressed = false;
            try
            {
                var player = __instance.player;
                if (inScript || why != "following" || __instance.Pointer != field || player == null) return;   // at their next step out
                Line(__instance, player, player.transform.localPosition);
            }
            catch (Exception e) { Hooks.WarnOnce("party followers' new order", e); }
        }

#if FF6_BUILD
        // The leader dismounts first. A resident puppet can still be a chocobo with
        // the character stored separately, sometimes even the previous slot occupant
        // after a scripted party change. Never undress the game's own event actors.
        static FieldEntityAssetStructure RiderArt(FieldController fc, int slot, FieldCharaEntity puppet)
        {
            var rider = puppet.ridingAssetStructure;
            var member = fc.GetPartyAssetMaster(slot);
            if (member == null || rider?.AssetId == member.Id) return rider;

            var cache = fc.mapManager?.entityAssetStructureCacheList;
            if (cache != null && !string.IsNullOrEmpty(member.AssetName) &&
                cache.TryGetValue(member.AssetName, out var assets) && assets != null)
            {
                foreach (var entry in assets)
                    if (entry.Value?.AssetId == member.Id) return entry.Value;
            }
            return null;   // Dress retries when this party member's field art loads
        }
#endif

        // who walks: the party's members in their order, without the leader on the map. False: someone's art isn't there yet
        static bool Dress(FieldController fc)
        {
            bool all = true;
            count = 0;
            var party = UserDataManager.Instance()?.GetCorpsListClone();
            var slots = fc.residentPartyEntityList;
            if (party == null || slots == null) return false;
            int leader = fc.GetPickupCharacterCorpsId();
            for (int slot = 0; slot < party.Count && slot < slots.Count && count < followers.Count; slot++)
            {
                if (slot == leader || party[slot] == null || party[slot].CharacterId <= 0) continue;
                var puppet = slots[slot]?.TryCast<FieldSpriteEntity>();
                var art = puppet?.AssetStructure;
#if FF6_BUILD
                var actor = puppet?.TryCast<FieldCharaEntity>();
                if (actor != null && actor.IsRiging) art = RiderArt(fc, slot, actor);
#endif
                if (art == null) { all = false; continue; }
                var f = followers[count++];
                f.Slot = slot;
                if (f.Asset == art.Pointer) continue;
                f.Entity.ClearSprite();
                f.Entity.SetAssetStructure(art);
                f.Asset = art.Pointer;
                f.Key = null;
                f.Walking = null;
                f.Facing = Vector2.zero;
                f.Layer = -1;
            }
            for (int i = count; i < followers.Count; i++) followers[i].Slot = -1;
            return all;
        }

        static void Place(FieldController fc, Follower f, int index, float t, Vector3 leader)
        {
            if (f.Slot < 0) { Show(f, false); return; }
            int k = steps.Count - 2 - index;
            Vector3 at; Vector2 facing; int layer; Step walking = null;
            if (k < 0)
            {
                // still on the tile the trail began at: one of them stands there, once the leader has left it
                bool first = index == 0 || k == -1;
                at = home; facing = homeFacing; layer = homeLayer;
                if (!first || Flat(at, leader) < 1f) { Show(f, false); return; }
            }
            else
            {
                var s = steps[k];
                at = Vector3.Lerp(s.From, s.To, t);
                at.x = Mathf.Round(at.x); at.y = Mathf.Round(at.y);
                facing = s.Dir;
                layer = t < 1f ? s.Layer : s.EndLayer;
                if (t < 1f) walking = s;
                if (Flat(at, leader) < 1f) { Show(f, false); return; }   // the leader turned back onto their tile
            }
            Show(f, true);
            var e = f.Entity;
            List(fc, e);
#if FF6_BUILD
            Tilt(fc, f);
#endif
            if (f.Layer != layer)
            {
                f.Layer = layer;
                e.gameObject.layer = layer;
                fc.ApplyMainViewCustomPropertiesToEntity(e);
                fc.AttachTransparentTexture(e);
            }
            e.transform.localPosition = at;
            Animate(f, walking, facing, t);
            e.LateUpdateEntity();   // the place its shader reads (water, tree tops)
        }

        static void Animate(Follower f, Step walking, Vector2 facing, float t)
        {
            var e = f.Entity;
            var key = walking?.Key;
            if (key == null || !e.ContainsAnimationKey(key))
            {
                f.Walking = null;
                if (f.Key == null && f.Facing == facing) return;
                f.Key = null;
                f.Facing = facing;
                // End the walk first: LookAt leaves a walk alone that is still playing the way it wants to face, so the
                // follower stood on the step's last drawn frame. The remaster's walks end on the standing one, so it only
                // showed with the SNES party sprites: SnesWalkCycle ends a step down or right on the stride (seen in game:
                // 25 of 47 stops, all down or right). The user, 2026-12-27.
                e.SpriteAnimLastField?.Stop(1f);
                e.LookAt(facing, true);
            }
            else
            {
                var anim = e.SpriteAnimLastField;
                if (f.Walking != walking)
                {
                    f.Walking = walking; f.Key = key; f.Facing = facing;
                    e.LookAt(facing, false);
                    // as the leader's own walk starts (FieldSpriteEntity.PlayMovingAnim). Not CueAnimation: it stops the
                    // animation on its last frame, and UpdateLinkToMove leaves a stopped one alone (0.5.78's followers slid)
                    anim?.PlayByPlayMode(key, 1f);
                }
                anim?.UpdateLinkToMove(t);
            }
            e.UpdateSprite(true);
        }

        // --- the poison flash ---------------------------------------------------------------------------------
        // Each poisoned step the game flashes the leader, whoever is ill (ConditionDamage.ExcuteEffect: the leader's
        // materials go to the one ShaderAnimation that tints them). With followers out, the flash goes on the ill
        // themselves; one who is still inside the leader flashes the leader.

        public override void Apply(Harmony h)
        {
            bool b = Hooks.Patch(h, typeof(ConditionDamage), nameof(ConditionDamage.Last_Map_IFootMonitor_ExcuteEffect), typeof(PartyFollowers),
                nameof(Flash_Prefix), nameof(Flash_Postfix));
            bool p = Hooks.Patch(h, typeof(FieldController), nameof(FieldController.ChangeAssetOfPartyPuppet), typeof(PartyFollowers),
                null, nameof(Party_Postfix));
            Kit.Info($"[followers] poison flash: ConditionDamage.ExcuteEffect {(b ? "hooked" : "NOT hooked")}; " +
                     $"party changes: FieldController.ChangeAssetOfPartyPuppet {(p ? "hooked" : "NOT hooked")}");
        }

        static string flashed = "none";

        // the last flash's colour comes off the ones it was on before the flash moves to others
        public static void Flash_Prefix(ConditionDamage __instance)
        {
            if (!Wanted || count == 0) return;
            try { __instance.animationController?.TryCast<Last.Map.Animation.ShaderAnimation>()?.ResetAnimation(); }
            catch (Exception e) { Hooks.WarnOnce("party followers' poison flash", e); }
        }

        public static void Flash_Postfix(ConditionDamage __instance)
        {
            if (!Wanted || count == 0) return;
            try
            {
                var flash = __instance.animationController?.TryCast<Last.Map.Animation.ShaderAnimation>();
                var fc = FieldMaps.Controller;
                var users = UserDataManager.Instance();
                var party = users?.GetCorpsListClone();
                var owned = users?.OwnedCharacterList;
                if (flash?.animation == null || fc?.player == null || party == null || owned == null) return;
                var on = new List<Material>();
                var who = new StringBuilder();
                bool leader = false;
                for (int slot = 0; slot < party.Count; slot++)
                {
                    int id = party[slot]?.CharacterId ?? 0;
                    if (id <= 0 || !IllOnFoot(owned, id)) continue;
                    var f = followers.Find(x => x.Slot == slot && x.Shown && x.Entity != null);
                    if (f == null && leader) continue;
                    if (f == null) leader = true;
                    who.Append(f != null ? $" slot {slot}" : $" leader (slot {slot})");
                    if (f != null) Materials(f.Entity, on);
                    else
                    {
                        var materials = fc.player.GetVisualInstanceMaterials();
                        for (int i = 0; materials != null && i < materials.Length; i++) on.Add(materials[i]);
                    }
                }
                if (on.Count == 0) return;   // nobody found: the game's own choice
                flash.materials = on.ToArray();
                flashed = who.ToString().Trim();
            }
            catch (Exception e) { Hooks.WarnOnce("party followers' poison flash", e); }
        }

        // the leader's list of what is tinted (GetVisualInstanceMaterials) is made when the map places a character, so a
        // follower has none: its body and head, from the renderers that draw them
        static void Materials(FieldNonPlayer e, List<Material> to)
        {
            var main = e.SpriteRenderer;
            var parent = main != null ? main.transform.parent : null;
            if (parent == null) { if (main != null) to.Add(main.material); return; }
            foreach (var r in parent.GetComponentsInChildren<SpriteRenderer>(false))
                if (r != null && r.sprite != null && r.gameObject.name.StartsWith("VisualInstance")) to.Add(r.material);
        }

        // a status that hurts with each step: the game's own test (ConditionDamage.CheckCondition), one with a field sound
        static bool IllOnFoot(Il2CppSystem.Collections.Generic.List<Last.Data.User.OwnedCharacterData> owned, int id)
        {
            for (int i = 0; i < owned.Count; i++)
            {
                if (owned[i] == null || owned[i].Id != id) continue;
                var list = owned[i].Parameter?.CurrentConditionList;
                for (int c = 0; list != null && c < list.Count; c++)
                    if (list[c] != null && list[c].FieldSeAssetId > 0) return true;
                return false;
            }
            return false;
        }

        // the game rebuilds its list of visible characters now and then: rejoin it
        static void List(FieldController fc, FieldNonPlayer e)
        {
            var list = fc.locationUpdateTargetEntityList;
            if (list == null) return;
            for (int i = list.Count - 1; i >= 0; i--)
                if (list[i]?.Pointer == e.Pointer) return;
            list.Add(e);
        }

#if FF6_BUILD
        // FF VI's world map is seen at a tilt on foot too: that view places, turns and sizes only the characters in
        // its own list, each through a BirdViewPuppet (made as the game makes the ones of its own party copies)
        static void Tilt(FieldController fc, Follower f)
        {
            if (!fc.IsBirdView)
            {
                if (f.Tilted) { f.Tilted = false; f.Puppet?.SetupNormalView(); }   // upright and full size again
                return;
            }
            var view = fc.birdViewController;
            if (view == null) return;
            if (f.Puppet == null || f.Puppet.positionAnchor == null)
            {
                // CreateResidentBirdviewEntity's own two steps (its `ref List` can't be called from here)
                f.Puppet = fc.mapManager.CreateBirdviewEntityData(fc.mapManager.rootObjectTransform, null, f.Entity, false);
                if (f.Puppet == null) return;
                f.Puppet.Initialize(true, 0f);
            }
            f.Tilted = true;
            var all = view.puppetList;
            for (int i = 0; all != null && i < all.Count; i++)
                if (all[i]?.Pointer == f.Puppet.Pointer) return;
            var add = new Il2CppSystem.Collections.Generic.List<BirdViewPuppet>();
            add.Add(f.Puppet);
            view.AddPuppet(add, false);
        }

        static void Untilt(Follower f)
        {
            if (f.Puppet == null) return;
            FieldMaps.Controller?.birdViewController?.puppetList?.Remove(f.Puppet);
            f.Puppet.Dispose();   // with its anchors and the follower itself
            f.Puppet = null;
        }
#endif

        static void Show(Follower f, bool on)
        {
            if (f.Entity == null) return;
            if (on == f.Shown && f.Entity.gameObject.activeSelf == on) return;
            f.Shown = on;
            f.Key = null;
            f.Walking = null;
            f.Facing = Vector2.zero;
            if (on)
            {
                f.Entity.Show(0f);
                // never in the leader's way, never someone to talk to
                f.Entity.SetCollisionEnabled(false);
                var box = f.Entity.BoxCollider2D;
                if (box != null) box.enabled = false;
            }
            else f.Entity.gameObject.SetActive(false);
        }

        static void HideAll(string reason)
        {
            why = reason;
            foreach (var f in followers) Show(f, false);
        }

        // no trail: they file out from the leader's tile again
        static void Reset(string reason)
        {
            HideAll(reason);
            steps.Clear();
            haveHome = false;
        }

        static void Drop(string reason)
        {
            Reset(reason);
            var list = FieldMaps.Controller?.locationUpdateTargetEntityList;
            foreach (var f in followers)
            {
                if (f.Entity == null) continue;
                if (list != null && FieldMaps.Controller.Pointer == field) list.Remove(f.Entity);
#if FF6_BUILD
                Untilt(f);
                if (f.Entity == null) continue;
#endif
                UnityEngine.Object.Destroy(f.Entity.gameObject);
            }
            followers.Clear();
            field = IntPtr.Zero;
        }

        // --- scripts ------------------------------------------------------------------------------------------
        // Any dialogue or event puts the party back inside the leader (the user, 2026-12-24): scripts bring party
        // members out and move them through the game's own copies, so there must never be a second one standing
        // about. They file out again from the leader once control is back and the leader walks.

        static bool inScript;
        static string scriptWhy = "none";

        public override void Update()
        {
            if (!Wanted) { if (followers.Count > 0) Drop("off"); return; }
            try { WatchScripts(); }
            catch (Exception e) { Hooks.WarnOnce("party followers' scripts", e); }
        }

        static void WatchScripts()
        {
            string now = ScriptRunning();
            if (now == null) { inScript = false; return; }
            if (inScript) return;
            inScript = true;
            scripts++;
            scriptWhy = now;
            Reset(now);
            dressed = false;   // scripts change the party and its art
        }

        // null: the player has the controls, or is in a menu, or a battle was met on the way (the trail waits)
        static string ScriptRunning()
        {
            var state = FieldMaps.MainGameState;
            switch (state)
            {
                case SubSceneManagerMainGame.State.Player:
                    var core = Last.Interpreter.Integrator.Instance;
                    return core != null && MapScripts.MainCoreAlive(core) ? "script" : null;
                case SubSceneManagerMainGame.State.Menu:
                case SubSceneManagerMainGame.State.GpsMenu:
                case SubSceneManagerMainGame.State.ExpandMinimap:
                case SubSceneManagerMainGame.State.FieldHelp:
                case SubSceneManagerMainGame.State.MenuLibraryUi:
                case SubSceneManagerMainGame.State.MenuLibraryInfo:
                case SubSceneManagerMainGame.State.Battle:
                    return null;
                default:
                    return state?.ToString() ?? "no field";
            }
        }

        // the followers drawn now (PixelCrt puts them on the world map's pixel grid with the leader)
        internal static IEnumerable<FieldEntity> OnScreen()
        {
            foreach (var f in followers)
                if (f.Shown && f.Entity != null) yield return f.Entity;
        }

        // --- test ---------------------------------------------------------------------------------------------

        internal static string Describe()
        {
            var sb = new StringBuilder($"followers {(Wanted ? "on" : "off")}: ");
            int shown = 0;
            foreach (var f in followers) if (f.Entity != null && f.Entity.gameObject.activeInHierarchy) shown++;
            var fc = FieldMaps.Controller;
            sb.Append($"shown {shown} of {count} ({why}), steps {steps.Count}, made {madeCount}, resets {resets}, scripts {scripts} (last: {scriptWhy}), flashed {flashed}, ");
            sb.Append($"state {FieldMaps.MainGameState}, map {map}, view {(fc != null ? fc.MapViewType.ToString() : "-")}");
            var p = fc?.player;
            if (p != null) sb.Append($"\n {Order(p)}\n leader {Look(p)} key {p.GetCurrentAnimKey()} move {(int)p.moveState}");
            foreach (var f in followers)
                if (f.Entity != null) sb.Append($"\n {f.Entity.gameObject.name} slot {f.Slot} {(f.Entity.gameObject.activeInHierarchy ? "shown" : "hidden")} {Look(f.Entity)} key {f.Key ?? "stand"} now {(f.Asset != IntPtr.Zero ? f.Entity.GetCurrentAnimKey() : "-")}{(MidStep(f) ? " MID-STEP" : "")}");
            return sb.ToString();
        }

        // standing, but not on the walk's last frame (the standing one)
        static bool MidStep(Follower f)
        {
            var anim = f.Asset != IntPtr.Zero && f.Shown && f.Key == null ? f.Entity.SpriteAnimLastField : null;
            return anim != null && anim.nowAnimTime < anim.AnimTime * 0.99f;
        }

        // a test's poison: the member in that party slot, or the next one filled
        internal static string Poison(int slot)
        {
            var party = UserDataManager.Instance()?.GetCorpsListClone();
            while (party != null && slot < party.Count && (party[slot]?.CharacterId ?? 0) <= 0) slot++;
            if (party == null || slot >= party.Count) return "error: nobody there";
            var all = MasterManager.Instance?.GetList<Condition>();
            if (all == null) return "error: no conditions";
            foreach (var c in all)
            {
                if (c.Value == null || c.Value.FieldSeAssetId <= 0) continue;
                new OwnedCharacterClient().AddCondition(party[slot].CharacterId, c.Value.Id);
                return $"slot {slot} (character {party[slot].CharacterId}) has condition {c.Value.Id}, type {c.Value.ConditionType}";
            }
            return "error: no condition hurts on foot";
        }

        // a test's new leader, the way the game switches them; the line is read in the same frame
        internal static string Lead(int slot)
        {
            var fc = FieldMaps.Controller;
            if (fc?.player == null) return "error: no field";
            string Line() { var sb = new StringBuilder($"leader {fc.GetPickupCharacterCorpsId()}, behind"); foreach (var f in followers) sb.Append($" {f.Slot}"); return sb.ToString(); }
            var before = Line();
            fc.Last_Map_IMapAccessor_ChangePlayableCharacter(slot);
            return $"line: {before} -> {Line()}";
        }

        // a test's way to a chat: the leader onto the tile below someone with something to say
        internal static string Beside()
        {
            var fc = FieldMaps.Controller;
            var player = fc?.player;
            if (player == null || FieldMaps.MainGameState != SubSceneManagerMainGame.State.Player) return "error: needs the idle field";
            foreach (var e in fc.entityList)
            {
                var npc = e?.TryCast<FieldNonPlayer>();
                var who = npc?.Property?.TryCast<PropertyNpc>();
                if (who == null || who.ScriptId <= 0 || !npc.gameObject.activeInHierarchy) continue;
                var at = npc.transform.position;
                if (skipBeside-- > 0) continue;
                player.transform.position = new Vector3(at.x, at.y - Tile, player.transform.position.z);
                skipBeside = ++besideCount;
                return $"beside {npc.gameObject.name}, script {who.ScriptId}, at {at.x:0.#},{at.y:0.#}";
            }
            skipBeside = besideCount = 0;
            return "error: nobody to talk to";
        }
        static int skipBeside, besideCount;   // each call takes the next one

        // a test's chat with the followers out: someone with something to say onto the tile the leader faces
        internal static string Call()
        {
            var fc = FieldMaps.Controller;
            var player = fc?.player;
            if (player == null || FieldMaps.MainGameState != SubSceneManagerMainGame.State.Player) return "error: needs the idle field";
            foreach (var e in fc.entityList)
            {
                var npc = e?.TryCast<FieldNonPlayer>();
                var who = npc?.Property?.TryCast<PropertyNpc>();
                if (who == null || who.ScriptId <= 0 || !npc.gameObject.activeInHierarchy || !npc.CanAction) continue;
                var at = player.transform.position;
                var facing = player.GetNormalizedDirectionVector();
                npc.transform.position = new Vector3(at.x + facing.x * Tile, at.y + facing.y * Tile, at.z);
                return $"called {npc.gameObject.name}, script {who.ScriptId}, facing {facing.x:0},{facing.y:0}";
            }
            return "error: nobody to talk to";
        }

        // a test's vehicle: an event's own calls, by name (which vehicles there are differs per game); no name: the names
        internal static string Ride(string name)
        {
            var calls = typeof(Last.Interpreter.Instructions.SystemCall.Current);
            if (name == null)
            {
                var names = new List<string>();
                foreach (var c in calls.GetMethods()) if (c.IsStatic && c.Name.StartsWith("GetO")) names.Add(c.Name);
                return "calls: " + string.Join(" ", names);
            }
            if (int.TryParse(name, out int state))   // FF I has no such calls: the leader's move state alone (3: the ship ...), 0 back on foot
            {
                var player = FieldMaps.Controller?.player;
                if (player == null) return "error: no field";
                foreach (var m in typeof(FieldPlayer).GetMethods())
                {
                    var takes = m.GetParameters();
                    if (m.Name != "ChangeMoveState" || takes.Length == 0 || !takes[0].ParameterType.IsEnum) continue;
                    var given = new object[takes.Length];
                    given[0] = Enum.ToObject(takes[0].ParameterType, state);
                    for (int i = 1; i < given.Length; i++) given[i] = takes[i].ParameterType.IsValueType ? Activator.CreateInstance(takes[i].ParameterType) : null;
                    m.Invoke(player, given);
                    return $"move state {(int)player.moveState} ({player.moveState})";
                }
                return "error: no ChangeMoveState";
            }
            var call = AccessTools.Method(calls, name);
            if (call == null) return $"error: this game has no {name}";
            try { return $"{name}: {call.Invoke(null, new object[] { null })}"; }
            catch (Exception e) { return $"error: {name}: {(e.InnerException ?? e).Message}"; }
        }

        static string Look(FieldSpriteEntity e)
        {
            var at = e.transform.localPosition;
            var v = e.VisualParent != null ? e.VisualParent.position : Vector3.zero;
            var sr = e.SpriteRenderer;
            return $"at {at.x:0.#},{at.y:0.#},{at.z:0.#} drawn {v.x:0.#},{v.y:0.#},{v.z:0.##} layer {e.gameObject.layer} " +
                   $"sprite {(sr != null && sr.sprite != null ? sr.sprite.name + "/" + sr.sprite.texture?.name : "none")} alpha {(sr != null ? sr.color.a : 0f):0.##}";
        }
    }
}
