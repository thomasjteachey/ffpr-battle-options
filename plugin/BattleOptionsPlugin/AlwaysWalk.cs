using System;
using System.Collections.Generic;
using System.Text;
using Last.Entity.Field;
using Last.Map;
using PrKit;
using FieldState = Last.Management.SubSceneManagerMainGame.State;
using UnityEngine;

namespace BattleOptions
{
    // Always Walk Animation: everyone on the field steps in place while they stand still, as in the early Dragon
    // Quests (the user, 2026-12-27), and at the same pace while they walk or dash. Off by default; all six games.
    //
    // The game can do this itself for a townsperson (FieldNonPlayerController.MoveStamp: the walk of the way they
    // face, played as a loop), but a loop shows in the character's state, and that state is read: a scene waits for
    // IsPlayingAnim to end or for GetAnimLoopCount to change (Puppet.PlayAnim, PlayAnimationInstruction), and a
    // townsperson only turns back after a chat while nothing plays (FieldNonPlayerController.Setup and its kin). So
    // nothing of the game's is changed here. The step is only drawn: once the game has placed everybody
    // (LateUpdate), a standing or walking character's renderer gets the walk's other pictures, by the game's own last step of
    // showing a frame (FieldCharaEntity.UpdateSprite: head, shadow and the shader's rows). The game compares the
    // picture on the renderer with the one it wants, so its next animation shows as always.
    //
    // Who steps: a character whose animation is one of the four walks the game stands people on (Default, WalkB, WalkL,
    // WalkR and their other foot, "-S"), made to be linked to movement (AnimationPlayMode.LinkToMovement), and playing or at
    // rest on its last frame. Checked against every field character of the six games (mo_ff*, 2026-12-27): that is each person and
    // walking creature; animals, flames, save points and other things run loops of their own and poses have other
    // names. A few effects are linked to movement too (a crystal's shard, FF V's chocobo riders in flight ...): they
    // have no four-way walk and three or more pictures, and stay as they are.
    // A frame a scene holds on purpose (CueAnimation with a frame) is not the last one, and stays.
    class AlwaysWalk : Feature
    {
        internal static bool On => Settings.AlwaysWalk?.Value == true;

        const float PoseTime = 0.2f;        // each picture, as the townspeople the games themselves have marching (FF IV's, for one)
        const float Settle = 0.1f;          // standing for this long: not the moment between two gestures
        const int GatherFrames = 15;

        sealed class Pose
        {
            public string Key;     // the animation and the frame of it whose picture this is
            public int Frame;
            public bool Flip;
            public Vector3 Offset;
        }

        sealed class Walker
        {
            public FieldCharaEntity Entity;            // null: not a character
            public FieldPlayer Player;                 // the leader
            public SpriteAnimLastFieldEntity Anim;     // the cycles are this one's: other art brings another
            public readonly Dictionary<string, List<Pose>> Cycles = new Dictionary<string, List<Pose>>();
            public float Still, Timer;
            public int At = -1;                        // the pose drawn (-1: none, the game's own picture)
            public int Beat;
            public string Key;
            public IntPtr Drawn;
            public bool DrawnFlip;
        }

        static readonly Dictionary<IntPtr, Walker> walkers = new Dictionary<IntPtr, Walker>();
        static readonly List<IntPtr> gone = new List<IntPtr>();
        static IntPtr field;
        static int gatherAt, listed = -1;
        static float clock;                            // one for everybody: they step together
        static int drawn, errors, stood;
        static double spent; static int ticks;         // its cost (test)

        internal static void Tick()
        {
            try
            {
                if (!On) { if (walkers.Count > 0) StandAll(); return; }
                var fc = FieldMaps.Controller;
                if (fc == null) return;                // a battle, the title: whoever steps is out of sight
                long from = System.Diagnostics.Stopwatch.GetTimestamp();
                Gather(fc);
                // Just skipping Step can leave someone standing on one foot until the next turn.
                bool paused = EventRunning() || DialogueOpen();
                if (!paused) clock += Time.deltaTime;
                int beat = (int)(clock / PoseTime);
                foreach (var w in walkers.Values)
                {
                    if (w.Entity is null) continue;
                    try { if (paused) Stand(w); else Step(w, beat); }
                    catch (Exception e) { errors++; w.Entity = null; Hooks.WarnOnce("always walk: a character", e); }
                }
                spent += (System.Diagnostics.Stopwatch.GetTimestamp() - from) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                ticks++;
                if (traceLeft > 0) Trace();
            }
            catch (Exception e) { errors++; Hooks.WarnOnce("always walk", e); }
        }

        static bool EventRunning()
        {
            var state = FieldMaps.MainGameState;
            if (state is FieldState.Event or FieldState.Message) return true;

            // Some events run in Player state. A map's background script can also stay alive
            // for the whole visit, even while the player walks around freely.
            var core = Last.Interpreter.Integrator.Instance;
            return MapScripts.MainCoreAlive(core)
                && !(state == FieldState.Player && core.scriptName?.StartsWith("sc_map_", StringComparison.Ordinal) == true);
        }

        static bool DialogueOpen()
        {
            // IsOpen can go false while the page is still visible, and choices can outlast the text.
            var message = Last.Message.MessageWindowManager.Instance;
            return (message != null && (message.IsOpen() || message.currentWindowController?.gameObject.activeInHierarchy == true))
                || Last.Message.MessageSelectWindowManager.Instance?.IsOpen() == true
                || Last.Management.MessageChoiceWindowManager.Instance?.IsOpen() == true;
        }

        // the characters the game draws now: its list of whom it places each frame (the leader, townspeople, a scene's
        // copies of the party, and our own Party Followers, who join it)
        static void Gather(FieldController fc)
        {
            var list = fc.locationUpdateTargetEntityList;
            if (list == null) return;
            if (fc.Pointer != field) { walkers.Clear(); field = fc.Pointer; listed = -1; }
            int n = list.Count;
            if (n == listed && Time.frameCount < gatherAt) return;
            listed = n;
            gatherAt = Time.frameCount + GatherFrames;
            for (int i = 0; i < n; i++)
            {
                var e = list[i];
                if (e == null || walkers.ContainsKey(e.Pointer)) continue;
                var chara = e.TryCast<FieldCharaEntity>();
                walkers[e.Pointer] = new Walker { Entity = chara, Player = chara?.TryCast<FieldPlayer>() };
            }
            gone.Clear();
            foreach (var (at, w) in walkers) if (w.Entity is not null && w.Entity == null) gone.Add(at);   // destroyed
            foreach (var at in gone) walkers.Remove(at);
        }

        static void Step(Walker w, int beat)
        {
            // the plain field reads first: most of the list is the game's spare party copies, parked out of sight
            var e = w.Entity;
            float timer = e.moveTimer;
            bool moving = e.moveTime > 0f && timer != w.Timer;   // a step the game has paused (a message) counts as standing
            w.Timer = timer;
            var anim = e.spriteAnimLastField;
            if (anim == null || !Walks(anim, moving) || e == null || !e.gameObject.activeInHierarchy || !OnFoot(w)) { w.Still = 0f; w.At = -1; return; }
            w.Still += Time.deltaTime;
            if (w.At < 0 && w.Still < Settle && !anim.IsPlay) return;   // walking joins the beat at once
            if (w.Anim is null || w.Anim.Pointer != anim.Pointer) { w.Anim = anim; w.Cycles.Clear(); w.At = -1; }
            var sr = anim.SpriteRenderer;
            var now = sr == null ? null : sr.sprite;
            if (now == null) return;
            // same beat, and the game hasn't drawn since: nothing to do (another way to face is another picture)
            if (w.At >= 0 && w.Beat == beat && w.Drawn == now.Pointer && w.DrawnFlip == sr.flipX) return;
            w.Beat = beat;
            var key = anim.SelectedKey;
            List<Pose> cycle = null;
            if (key != null && !w.Cycles.TryGetValue(key, out cycle)) w.Cycles[key] = cycle = Build(anim, key);
            if (cycle == null) { w.At = -1; return; }
            w.Key = key;
            int at = beat % cycle.Count;
            if (Draw(w, anim, sr, cycle[at])) w.At = at;
        }

        // Walking: the walk plays, linked to movement; at one pace for everybody, however fast they move. The game shows one
        // step a tile, so a dashing leader's feet raced while their followers kept the beat (the user, 2026-12-28).
        // Standing as the game leaves a character: the walk stopped on its last frame. After a step it is still linked to
        // movement; after a turn (LookAt, CueAnimation) it is the same walk in mode One. A walk that still plays while
        // nobody moves is a paused step (a message), or one the game keeps on its last frame.
        // Moved without a walk (pushed, carried): left alone.
        static bool Walks(SpriteAnimLastFieldEntity anim, bool moving)
        {
            var mode = anim.playingMode;
            if (anim.IsPlay) return mode == AnimationPlayMode.LinkToMovement;
            return !moving && (mode == AnimationPlayMode.LinkToMovement || mode == AnimationPlayMode.One)
                && anim.nowAnimTime >= anim.AnimTime * 0.99f;   // else a frame that is held on purpose
        }

        static bool OnFoot(Walker w)
        {
            if (w.Player is not null && !OnFoot(w.Player)) return false;
#if FF3_BUILD || FF5_BUILD || FF6_BUILD
            return !w.Entity.IsRiging;
#else
            return true;
#endif
        }

        static bool OnFoot(FieldPlayer player) => (int)player.moveState is 0 or 1;   // walk, dash; the rest ride, sail or fly

        static readonly string[] Ways = { "Default", "WalkB", "WalkL", "WalkR" };

        static List<Pose> Build(SpriteAnimLastFieldEntity anim, string key)
        {
            var way = key.EndsWith("-S", StringComparison.Ordinal) ? key.Substring(0, key.Length - 2) : key;   // the same foot first for everybody
            var data = anim.animAsset;
            if (data == null || Array.IndexOf(Ways, way) < 0) return null;
            var cycle = new List<Pose>();
            var pictures = new HashSet<string>();
            var seen = new HashSet<string>();
            for (var k = way; !string.IsNullOrEmpty(k) && seen.Add(k);)
            {
                var a = data.GetDataByName(k);
                var frames = a?.frames;
                if (frames == null || frames.Length == 0 || a.play_mode != (int)AnimationPlayMode.LinkToMovement) break;
                // each picture once, the standing one (the last frame) last: FF VI's side walk holds its pictures for
                // two and three frames of five
                var ids = new List<string>();
                var poses = new List<Pose>();
                for (int i = 0; i < frames.Length; i++)
                {
                    var f = frames[i];
                    bool flip = f.flip != a.is_reverse;
                    var id = $"{f.sprite_name}|{flip}";
                    int had = ids.IndexOf(id);
                    if (had >= 0 && i < frames.Length - 1) continue;
                    if (had >= 0) { ids.RemoveAt(had); poses.RemoveAt(had); }
                    ids.Add(id);
                    poses.Add(new Pose { Key = k, Frame = i, Flip = flip, Offset = new Vector3(f.offsetx, f.offsety, 0f) });
                }
                cycle.AddRange(poses);
                pictures.UnionWith(ids);
                k = a.next_anim_name;
            }
            bool walks = true;
            foreach (var each in Ways) walks &= data.GetDataByName(each) != null;
            return pictures.Count >= 2 && pictures.Count <= (walks ? 4 : 2) ? cycle : null;
        }

        static bool Draw(Walker w, SpriteAnimLastFieldEntity anim, SpriteRenderer sr, Pose p)
        {
            var frames = anim.GetAnimationKeyFrameSpriteList(p.Key);
            var want = frames != null && p.Frame < frames.Length ? frames[p.Frame] : null;
            if (want == null) return false;
            var playing = anim.playingAnimAsset;
            bool turned = playing != null && anim.flipX != playing.is_reverse;   // a scene's own mirroring
            sr.sprite = want;
            sr.flipX = p.Flip != turned;
            Vector3 at = anim.IntermediateOffset;   // a Vector2 in FF I, II and IV
            sr.transform.localPosition = at + p.Offset;
            w.Entity.UpdateSprite(true);
            w.Drawn = sr.sprite?.Pointer ?? IntPtr.Zero;   // the SNES sprites put their own copy there
            w.DrawnFlip = sr.flipX;
            drawn++;
            return true;
        }

        static void Stand(Walker w)
        {
            w.Still = 0f;
            if (w.At < 0) return;
            w.At = -1;
            if (w.Entity == null) return;
            var anim = w.Entity.SpriteAnimLastField;
            var sr = anim?.SpriteRenderer;
            if (sr == null || w.Anim is null || anim.Pointer != w.Anim.Pointer || anim.SelectedKey != w.Key) return;
            // Restore only our own picture. A scene may already have turned or posed this character.
            if (sr.sprite?.Pointer != w.Drawn || sr.flipX != w.DrawnFlip) return;
            if (!w.Cycles.TryGetValue(w.Key, out var cycle) || cycle == null) return;
            if (Draw(w, anim, sr, cycle.FindLast(p => p.Key == w.Key) ?? cycle[cycle.Count - 1])) stood++;
        }

        // switched off in the Config menu
        static void StandAll()
        {
            foreach (var w in walkers.Values)
            {
                try { Stand(w); }
                catch (Exception e) { errors++; Hooks.WarnOnce("always walk: standing again", e); }
            }
            walkers.Clear();
            field = IntPtr.Zero;
        }

        // --- test ---------------------------------------------------------------------------------------------

        // how long each picture stays up, as drawn, for the party on the field (bo alwayswalk trace <frames>)
        sealed class Seen { public IntPtr Picture; public bool Flip; public string Way; public float Held; public bool Whole; public readonly List<float> Times = new List<float>(); }
        static readonly Dictionary<string, Seen> seen = new Dictionary<string, Seen>();
        static int traceLeft;

        internal static string StartTrace(int frames) { seen.Clear(); traceLeft = frames; return $"always walk trace: {frames} frames"; }

        static void Trace()
        {
            traceLeft--;
            foreach (var w in walkers.Values)
            {
                if (w.Entity is null || w.Entity == null) continue;
                var name = w.Player is not null ? "leader" : w.Entity.gameObject.name;
                if (w.Player is null && !name.StartsWith("PartyFollower", StringComparison.Ordinal)) continue;
                var anim = w.Entity.SpriteAnimLastField;
                var sr = anim?.SpriteRenderer;
                if (sr?.sprite == null) continue;
                var way = w.Entity.gameObject.activeInHierarchy ? anim.SelectedKey?.Replace("-S", "") : null;
                if (!seen.TryGetValue(name, out var s) || s.Way != way)
                {
                    // out of sight, or turned: the picture that cuts short is no whole one
                    if (s == null) seen[name] = s = new Seen();
                    s.Way = way; s.Whole = false; s.Held = 0f; s.Picture = sr.sprite.Pointer; s.Flip = sr.flipX;
                }
                if (way == null) continue;
                if (s.Picture != sr.sprite.Pointer || s.Flip != sr.flipX)
                {
                    if (s.Whole) s.Times.Add(s.Held);
                    s.Whole = true; s.Held = 0f; s.Picture = sr.sprite.Pointer; s.Flip = sr.flipX;
                }
                s.Held += Time.deltaTime;
            }
        }

        internal static string DescribeTrace()
        {
            var sb = new StringBuilder($"always walk trace: {traceLeft} frames left");
            foreach (var (name, s) in seen)
            {
                float sum = 0f, least = float.MaxValue, most = 0f;
                foreach (var x in s.Times) { sum += x; least = Math.Min(least, x); most = Math.Max(most, x); }
                sb.Append(s.Times.Count == 0 ? $"; {name}: one picture" : $"; {name}: {s.Times.Count} pictures, {sum / s.Times.Count:0.000} s each ({least:0.000} to {most:0.000})");
            }
            return sb.ToString();
        }

        static string Leader()
        {
            var p = FieldMaps.Controller?.player;
            if (p == null) return "none";
            var sr = p.SpriteAnimLastField?.SpriteRenderer;
            return $"{(walkers.ContainsKey(p.Pointer) ? "listed" : "NOT listed")}, {(p.gameObject.activeInHierarchy ? "active" : "hidden")}, move state {(int)p.moveState}, " +
                   $"at {p.transform.localPosition.x:0},{p.transform.localPosition.y:0}, picture {(sr?.sprite != null ? sr.sprite.name : "none")} {(sr != null && sr.enabled ? "drawn" : "not drawn")} alpha {(sr != null ? sr.color.a : 0f):0.##}";
        }

        internal static string Describe()
        {
            int shown = 0, stepping = 0;
            var lines = new StringBuilder();
            foreach (var w in walkers.Values)
            {
                var e = w.Entity;
                if (e == null || !e.gameObject.activeInHierarchy || e.transform.localPosition.x > 20000f) continue;   // parked
                shown++;
                if (w.At >= 0) stepping++;
                var anim = e.SpriteAnimLastField;
                var sr = anim?.SpriteRenderer;
                var head = e.HeadSpriteRenderer;
                lines.Append($"\n {(w.Player is not null ? "LEADER " : "")}{e.gameObject.name}: {(w.At >= 0 ? $"pose {w.At}" : "still")} {anim?.SelectedKey ?? "no animation"} " +
                             $"{anim?.PlayingMode} play {anim?.IsPlay} {anim?.nowAnimTime:0.##}/{anim?.AnimTime:0.##} move {e.moveTimer:0.##}/{e.moveTime:0.##} " +
                             $"picture {(sr?.sprite != null ? sr.sprite.name : "none")}{(sr != null && sr.flipX ? " flipped" : "")} head {(head?.sprite != null ? head.sprite.name : "none")}");
            }
            var m = Last.Message.MessageWindowManager.Instance;
            lines.Append($"\n window {m?.IsOpen()} field {m?.IsOpenFieldMessage()} active {m?.currentWindowController?.gameObject.activeInHierarchy} playing {m?.isPlaying}");
            var text = $"always walk {(On ? "on" : "off")}: stepping {stepping} of {shown} shown, drawn {drawn}, stood again {stood}, errors {errors}, {(ticks > 0 ? spent / ticks : 0):0.###} ms a frame; leader {Leader()}{lines}";
            spent = 0; ticks = 0;
            return text;
        }
    }
}
