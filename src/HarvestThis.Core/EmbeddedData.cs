using System.Reflection;

namespace HarvestThis.Core;

/// <summary>Reads line-based corpora embedded from the Data/ folder. Blank lines and # comments are skipped.</summary>
internal static class EmbeddedData
{
    public static IReadOnlyList<string> ReadLines(string fileName)
    {
        var name = $"HarvestThis.Core.Data.{fileName}";
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Embedded resource '{name}' not found.");
        using var reader = new StreamReader(stream);

        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length > 0 && !line.StartsWith('#'))
            {
                lines.Add(line);
            }
        }

        return lines;
    }
}
