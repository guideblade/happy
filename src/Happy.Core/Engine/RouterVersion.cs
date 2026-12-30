namespace Happy.Core;

// Only Hash can be provisioned or used by the current restricted worker.
// Older pins identify installed engines during a live upgrade or rollback.
internal static class RouterVersion
{
    internal const string Hash = "8C5556B9EC49D0E5A983FF6EE2EBD06997989F191CF815AF5B77980159F23331";
    internal const string Zapret132 =
        "E8AC849722A7B70CE872520500CFB85A3152678D1E676268DAAB8B5B688FBDB3";
    internal const string BeforeZapret =
        "91DDD7C88CD90A0DBD4209E21741966015291CCF10977FAD2B49ACCC60E75DB2";
    internal const string PreviousHash =
        "E3C8ADDF51306EE3BEDDF8308325A86CCB6E50D199BD01DD5428DB43809EC97B";
}
