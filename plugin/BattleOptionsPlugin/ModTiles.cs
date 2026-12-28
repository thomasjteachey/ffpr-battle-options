using PrKit;

namespace BattleOptions
{
    // SNES Tiles is another look for the game's art, so what a mod draws itself stays the mod's (PrKit.ArtClaims):
    //  - a room the mod gave colors or tiles of its own (RoomColors' `rooms`): the whole room is left alone;
    //  - a tile sheet the mod repainted for every map that draws with it (`sheets`): that sheet is.
    // The mod paints the game's sheet in place and puts the game's pixels back once the next room is up, which can come
    // later in a frame than this plugin's turn. SNES Tiles starts from the sheet as it finds it, so after a room of the
    // mod's it waits a frame (Settling): the next room's copy would keep the mod's colors otherwise.
    // One of these for each painter (SnesRepaint, SnesMaps). No game types here: plugin/BattleOptions.Tests runs it.
    sealed class ModTiles
    {
        int map = -1, version = -1;

        internal string Room { get; private set; }      // the mod that draws the room on screen, or null
        internal bool Settling { get; private set; }

        // Every frame, with the room on screen. True when it is another, or a mod's claims have changed.
        internal bool Look(int room)
        {
            Settling = false;
            int now = ArtClaims.Version;
            if (room == map && now == version) return false;
            map = room;
            version = now;
            string by = ArtClaims.By(ArtClaims.OfRoom(room));
            Settling = Room != null && by == null;
            Room = by;
            return true;
        }

        // whether SNES Tiles may draw on this sheet, in this room
        internal bool Free(string sheet) => Room == null && ArtClaims.By(ArtClaims.OfAtlas(sheet)) == null;

        internal string Describe() => Room == null ? "" : $"; the room is {Room}'s own";
    }
}
