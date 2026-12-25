namespace PubgShare;

internal static class BuildFlags
{
    public static readonly bool AlwaysBroadcast =
#if ALWAYS_BROADCAST
        true;
#else
        false;
#endif
}
