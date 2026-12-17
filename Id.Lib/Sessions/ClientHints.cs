using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace Id.Lib.Sessions;

/// <summary>
/// User-Agent Client Hints as a browser sent them (raw header values, structured-field syntax).
/// Only Chromium browsers send them, and only over HTTPS. Sec-CH-UA, -Mobile and -Platform come on
/// every request; the others only after the server asked for them with Accept-CH (<see cref="AcceptCh"/>),
/// so they usually show up from the second request on.
/// </summary>
public sealed partial record ClientHints(
    string? Brands,
    string? FullVersionList,
    string? Platform,
    string? PlatformVersion,
    string? Model,
    string? Mobile,
    string? Arch,
    string? Bitness,
    string? FormFactors)
{
    /// <summary>The high-entropy hints we ask for in the Accept-CH response header.</summary>
    public const string AcceptCh =
        "Sec-CH-UA-Full-Version-List, Sec-CH-UA-Platform-Version, Sec-CH-UA-Model, Sec-CH-UA-Arch, Sec-CH-UA-Bitness, Sec-CH-UA-Form-Factors";

    private const int MaxLength = 256;

    /// <summary>The hints of a request, or null when it sent none (Firefox, Safari, plain HTTP).</summary>
    public static ClientHints? From(IHeaderDictionary headers)
    {
        string? H(string name) => headers.TryGetValue(name, out var v) && v.ToString() is { Length: > 0 } s
            ? s.Length <= MaxLength ? s : s[..MaxLength]
            : null;

        var hints = new ClientHints(H("Sec-CH-UA"), H("Sec-CH-UA-Full-Version-List"), H("Sec-CH-UA-Platform"),
            H("Sec-CH-UA-Platform-Version"), H("Sec-CH-UA-Model"), H("Sec-CH-UA-Mobile"), H("Sec-CH-UA-Arch"),
            H("Sec-CH-UA-Bitness"), H("Sec-CH-UA-Form-Factors"));
        return hints == Empty ? null : hints;
    }

    private static readonly ClientHints Empty = new(null, null, null, null, null, null, null, null, null);

    /// <summary>A structured-field string without its quotes: <c>"Windows"</c> → Windows. Empty → null.</summary>
    public static string? Unquote(string? value) =>
        value?.Trim().Trim('"') is { Length: > 0 } s ? s : null;

    /// <summary>
    /// The browser's own brand and version from a brand list (<c>"Brave";v="143", "Chromium";v="143",
    /// "Not A(Brand";v="24"</c>). Skips the made-up "GREASE" brand and plain Chromium when there is a
    /// more specific one.
    /// </summary>
    public static (string Name, string Version)? Brand(string? list)
    {
        if (list is null)
            return null;
        var brands = BrandRegex().Matches(list)
            .Select(m => (Name: m.Groups[1].Value, Version: m.Groups[2].Value))
            .Where(b => !b.Name.Contains("Not", StringComparison.Ordinal) || b.Name.All(char.IsLetter))
            .ToList();
        return brands.FirstOrDefault(b => b.Name != "Chromium") is { Name: not null } specific
            ? specific
            : brands.FirstOrDefault(b => b.Name == "Chromium") is { Name: not null } chromium ? chromium : null;
    }

    [GeneratedRegex("\"([^\"]*)\"\\s*;\\s*v=\"([^\"]*)\"")]
    private static partial Regex BrandRegex();
}
