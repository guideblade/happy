namespace Happy.Core;

// One router pin for the editor, worker and packaging scripts. A previous
// image may be recognized during an upgrade but lacks Windows case folding.
internal static class RouterVersion
{
    internal const string Hash = "91DDD7C88CD90A0DBD4209E21741966015291CCF10977FAD2B49ACCC60E75DB2";
    internal const string PreviousHash =
        "E3C8ADDF51306EE3BEDDF8308325A86CCB6E50D199BD01DD5428DB43809EC97B";
}
