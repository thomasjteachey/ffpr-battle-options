namespace BattleOptions
{
    static class BattleInputTiming
    {
        // The menu adds scaled deltaTime while inputWait <= 0.23, then switches from
        // GetKeyDown to GetKey. Offset that addition before the comparison so even the
        // frame crossing the threshold uses real time. Leave a completed wait alone.
        internal static float BeforeTick(float wait, float scaled, float real) =>
            wait <= 0.23f && scaled > real ? wait - (scaled - real) : wait;
    }
}
