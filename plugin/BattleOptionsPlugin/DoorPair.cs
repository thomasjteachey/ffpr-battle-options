using System.Collections.Generic;

namespace BattleOptions
{
    // A door occupies two isolated cells in a column. Cells with authored
    // scene frames are handled as a single native event instead.
    static class DoorPair
    {
        internal static bool Matches(HashSet<int> playing, HashSet<int> nativeScenes, int top, int width)
        {
            int bottom = top + width;
            return playing.Contains(top) && playing.Contains(bottom) &&
                   !nativeScenes.Contains(top) && !nativeScenes.Contains(bottom) &&
                   !playing.Contains(top - width) && !playing.Contains(bottom + width) &&
                   !playing.Contains(top - 1) && !playing.Contains(top + 1) &&
                   !playing.Contains(bottom - 1) && !playing.Contains(bottom + 1);
        }
    }
}
