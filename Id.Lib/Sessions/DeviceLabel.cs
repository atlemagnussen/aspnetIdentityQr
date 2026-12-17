namespace Id.Lib.Sessions;

/// <summary>
/// A readable device name from a User-Agent ("Firefox on Linux"). Good enough to recognise your own
/// devices; not a full User-Agent parser.
/// </summary>
public sealed record DeviceLabel(string Browser, string Os, bool Mobile)
{
    public override string ToString() => $"{Browser} on {Os}";

    public static DeviceLabel? From(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
            return null;
        var ua = userAgent;

        // Order matters: Edge and Opera also say "Chrome", Chrome also says "Safari".
        var browser = ua switch
        {
            _ when ua.Contains("Edg/") || ua.Contains("EdgA/") || ua.Contains("EdgiOS/") => "Edge",
            _ when ua.Contains("OPR/") || ua.Contains("Opera") => "Opera",
            _ when ua.Contains("Firefox/") || ua.Contains("FxiOS/") => "Firefox",
            _ when ua.Contains("SamsungBrowser/") => "Samsung Internet",
            _ when ua.Contains("Chrome/") || ua.Contains("CriOS/") => "Chrome",
            _ when ua.Contains("Safari/") => "Safari",
            _ => "Unknown browser",
        };
        // iPadOS 13+ says "Macintosh"; can't tell it from a Mac without client hints.
        var os = ua switch
        {
            _ when ua.Contains("iPhone") => "iPhone",
            _ when ua.Contains("iPad") => "iPad",
            _ when ua.Contains("Android") => "Android",
            _ when ua.Contains("Windows") => "Windows",
            _ when ua.Contains("CrOS") => "ChromeOS",
            _ when ua.Contains("Mac OS X") || ua.Contains("Macintosh") => "macOS",
            _ when ua.Contains("Linux") => "Linux",
            _ => "unknown OS",
        };
        var mobile = os is "iPhone" or "Android" || ua.Contains("Mobile");
        return new DeviceLabel(browser, os, mobile);
    }
}
