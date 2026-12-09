using System;
using System.Globalization;

namespace ThoseDamnMods.Models;

/// <summary>Formatting helpers shared by the UI, the chat lines and the reports.</summary>
public static class Format
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB"];

    /// <summary>A byte count at a sensible scale. A 144 GB library needs the big units.</summary>
    public static string Bytes(long bytes)
    {
        if (bytes <= 0) return "0 B";

        double value = bytes;
        var unit = 0;

        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        var digits = unit == 0 ? 0 : value < 10 ? 2 : value < 100 ? 1 : 0;

        return value.ToString("F" + digits, CultureInfo.InvariantCulture) + " " + Units[unit];
    }

    /// <summary>A date, or an em dash when we have none.</summary>
    public static string Date(DateTimeOffset? when) =>
        when is null ? "—" : when.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>How long ago, in the roughest unit that still says something.</summary>
    public static string Ago(DateTimeOffset? when)
    {
        if (when is null) return "—";

        var span = DateTimeOffset.UtcNow - when.Value;

        if (span.TotalDays < 0) return "in the future";
        if (span.TotalDays < 1) return "today";
        if (span.TotalDays < 2) return "yesterday";
        if (span.TotalDays < 60) return $"{(int)span.TotalDays} days ago";
        if (span.TotalDays < 730) return $"{(int)(span.TotalDays / 30)} months ago";

        return $"{(int)(span.TotalDays / 365)} years ago";
    }

    /// <summary>Quotes and escapes one CSV field, so a mod name with a comma cannot break a row.</summary>
    public static string Csv(string? value)
    {
        var text = value ?? "";

        if (text.IndexOfAny([',', '"', '\n', '\r']) < 0) return text;

        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    /// <summary>
    /// Escapes a value going into a markdown table cell.
    ///
    /// Mod folder names in a real library contain pipes and brackets, and a bare pipe would split
    /// the cell and shift every column after it.
    /// </summary>
    public static string MarkdownCell(string? value)
    {
        var text = (value ?? "").Replace("|", "\\|");

        return text.Replace("\r", " ").Replace("\n", " ");
    }
}
