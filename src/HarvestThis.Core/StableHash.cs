namespace HarvestThis.Core;

/// <summary>FNV-1a over UTF-16 code units: stable across processes and .NET versions, unlike string.GetHashCode.</summary>
public static class StableHash
{
    public static int Of(string text)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var c in text)
            {
                hash = (hash ^ c) * 16777619u;
            }

            return (int)(hash & 0x7fffffff);
        }
    }
}
