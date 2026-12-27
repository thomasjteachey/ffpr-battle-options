// FF I to III builds only (BattleOptionsPlugin.csproj): stands in for the kit's RoomColors.cs, which doesn't compile for
// these games at kit 1e3e8e5 (MapCustomProperties has no paletteAnimTex there). Extra Options paints no room colors;
// the kit's `roomcolors` test command is the only thing that asks.
namespace PrKit
{
    public static class RoomColors
    {
        public static string Describe() => "room colors: not in this game's build";
    }
}
