using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Last.Management;
using Last.Map;
using Last.UI;
using Last.UI.Gps;
using GpsRow = Last.Data.Master.Gps;

namespace PrKit
{
    // Which places the world map names. The remasters show a place's name in the map menu's list, and its point bright on
    // the minimap and the map menu, only once the party has been there: each point of the game's gps_point table has a story
    // flag (map_flag), read when the world map's points are made (MapUIManager.LoadGpsAsset -> GpsPoint.Initialize). A mod
    // whose world is open from the start says here which ones show anyway:
    //     MapPlaces.Named = point => true;       // a gps_point id: true named, false not, null as the game has it
    //     MapPlaces.Apply(harmony);
    // It is asked for each point on each load of a world map, and only what the map shows changes: no story flag is set, so
    // a save made with it is the game's own. The game also keeps some points off the map for a part of its story
    // (MiscAssetDesc.gps_point_extension_data_list): one the mod names is there all the same. Points the game never shows
    // (display_flag 0) stay off.
    //
    // The points are those of the world the party is in, too. Which picture and list a world map has is a row of the gps
    // table (GpsCommonData.GpsId), and only an event command changes it (ChangeGpsData). FF V's third world runs it by
    // story flags alone: with none of them set, as in a mod whose events are its own, it showed the second world's map.
    // A row of another world gives way to the first one of the world the party is in; a row of the same world stays.
    public static class MapPlaces
    {
        public static Func<int, bool?> Named;

        static bool applied, hooked, loads;
        public static bool Hooked => hooked;

        public static bool Apply(Harmony h, string logTag = "[kit]")
        {
            if (applied) return hooked;
            applied = true;
            hooked = Hooks.Patch(h, typeof(GpsPoint), "Initialize", typeof(MapPlaces), prefix: nameof(Initialize_Prefix));
            loads = Hooks.Patch(h, typeof(MapUIManager), "LoadGpsAsset", typeof(MapPlaces), prefix: nameof(Load_Prefix), postfix: nameof(Load_Postfix));
            Harness.Register("mapplaces", Command, "mapplaces [menu]: the places the world map names and those it doesn't (menu: open the map menu first); with the menu open, its list");
            Kit.Info($"{logTag} map places: {(hooked ? "the mod says which the world map names" : "no hook, as the game has them")}{(loads ? "" : "; no hook on the map's load")}");
            return hooked;
        }

        // __2: the point's story flag as the game read it
        public static void Initialize_Prefix(GpsPoint __instance, ref bool __2)
        {
            try { __2 = Named?.Invoke(__instance.Id) ?? __2; }
            catch (Exception e) { Hooks.WarnOnce("map-places", e); }
        }

        // the game reads the row and the points it holds back inside this call
        public static void Load_Prefix(MapUIManager __instance, ref Held __state)
        {
            __state = null;
            try
            {
                OwnWorld(__instance.gpsCommonData);
#if FF5_BUILD || FF6_BUILD
                var desc = global::Misc.MiscAssetDescAccessor.Desc;
                var held = desc?.gps_point_extension_data_list;
                if (Named == null || held == null) return;
                var kept = held.Where(d => d == null || Named(d.gps_point_id) != true).ToArray();
                if (kept.Length == held.Length) return;
                __state = new Held { Desc = desc, List = held };
                desc.gps_point_extension_data_list = kept;
#endif
            }
            catch (Exception e) { Hooks.WarnOnce("map-places-load", e); }
        }

        public static void Load_Postfix(Held __state)
        {
#if FF5_BUILD || FF6_BUILD
            if (__state != null) __state.Desc.gps_point_extension_data_list = __state.List;
#endif
        }

        // the game's own list, while a load reads the mod's (FF IV has none)
        public sealed class Held
        {
#if FF5_BUILD || FF6_BUILD
            internal global::Misc.MiscAssetDesc Desc;
            internal Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<global::Misc.MiscAssetDesc.GpsPointExtensionData> List;
#endif
        }

        static void OwnWorld(GpsCommonData now)
        {
            if (now == null) return;
            var row = Master.Get<GpsRow>(now.GpsId);
            GpsRow own = null;
            var all = Master.All<GpsRow>();
            if (row == null || all == null) return;
            foreach (var r in all)
                if (r.Value.MapId == now.MapId && (own == null || r.Value.Id < own.Id)) own = r.Value;
            if (own == null || own.GpsPointGroupId == row.GpsPointGroupId) return;
            Kit.Info($"[kit] map places: map {now.MapId} had the map of another world (row {row.Id}): its own, row {own.Id}");
            now.GpsId = own.Id;
        }

        static string Name(GpsPoint p) => p.AreaId == 0 ? "-" : MessageManager.Instance?.GetMessage(p.AreaMesId, false) ?? "?";

        // what the map shows now (tests): the minimap's points as the game made them, and the open menu's own rows
        public static string Describe()
        {
            var points = MapUIManager.Instance?.gpsOverlay?.gpsPointList;
            if (points == null) return "no world map";
            var all = new List<GpsPoint>();
            foreach (var p in points)
                if (p != null) all.Add(p);
            string List(bool named) => string.Join(", ", all.Where(p => p.IsTraverse == named).Select(p => $"{p.Id} {Name(p)}"));
            var world = MapUIManager.Instance.gpsCommonData;
            var text = $"map {world?.MapId} (row {world?.GpsId}): {all.Count(p => p.IsTraverse)} of {all.Count} points named: {List(true)} | not: {List(false)}";
            var menu = GpsMenuUIManager.Instance;
            var rows = menu != null && menu.IsOpen ? menu.controller?.listController?.placeContentList : null;
            if (rows == null) return text + " | menu closed";
            var shown = new List<string>();
            for (int i = 0; i < rows.Count; i++)
                if (rows[i] != null && rows[i].gameObject.activeSelf) shown.Add(rows[i].AreaMessage);
            return $"{text} | menu: {shown.Count} rows: {string.Join(", ", shown)}";
        }

        static string Command(string[] a)
        {
            if (a.Length > 0 && a[0] == "menu")
            {
                var map = UnityEngine.Object.FindObjectOfType<FieldMap>();
                if (map == null) return "error: not on the field";
                map.RequestShowGpsMenu(false);
            }
            return "mapplaces: " + Describe();
        }
    }
}
