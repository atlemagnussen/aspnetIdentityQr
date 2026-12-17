using System.Text.RegularExpressions;

namespace Id.Lib.Sessions;

public enum FormFactor { Desktop, Phone, Tablet }

/// <summary>
/// A readable description of a browser ("Chrome 143 on Windows 11", model "Pixel 8"), from its User-Agent
/// and, when a Chromium browser sent them, its client hints. Good enough to recognise your own devices;
/// not a full User-Agent parser.
///
/// The User-Agent alone is vague on purpose nowadays: Chromium freezes it ("Windows NT 10.0" also on
/// Windows 11, "Mac OS X 10_15_7", "Android 10; K" without the model), and so does Firefox for the OS
/// version. Client hints give the real values, so they win when present.
/// </summary>
public sealed partial record DeviceLabel(
    string Browser,
    string? BrowserVersion,
    string Os,
    string? OsVersion,
    string? Model,
    string? Architecture,
    FormFactor FormFactor)
{
    public bool Mobile => FormFactor is FormFactor.Phone or FormFactor.Tablet;

    public override string ToString() =>
        $"{Browser}{(BrowserVersion is null ? "" : " " + BrowserVersion)} on {Os}{(OsVersion is null ? "" : " " + OsVersion)}";

    public static DeviceLabel? From(string? userAgent, ClientHints? hints = null)
    {
        if (string.IsNullOrWhiteSpace(userAgent) && hints is null)
            return null;
        var ua = userAgent ?? "";

        var (browser, browserVersion) = BrowserFromUserAgent(ua);
        // The hints name the real brand (Brave, Vivaldi and Opera look like Chrome in the User-Agent)
        // and the full version.
        if (ClientHints.Brand(hints?.FullVersionList ?? hints?.Brands) is var (brand, version))
        {
            browser = BrandName(brand);
            browserVersion = Major(version);
        }

        var (os, osVersion, model) = OsFromUserAgent(ua);
        if (ClientHints.Unquote(hints?.Platform) is { } platform)
        {
            os = platform == "Chrome OS" ? "ChromeOS" : platform;
            osVersion = PlatformVersion(os, ClientHints.Unquote(hints?.PlatformVersion)) ?? (os == "Windows" ? null : osVersion);
        }
        model = ClientHints.Unquote(hints?.Model) ?? model;

        var architecture = ClientHints.Unquote(hints?.Arch) is { } arch
            ? arch + (ClientHints.Unquote(hints?.Bitness) is { } bits ? $" {bits}-bit" : "")
            : ArchitectureFromUserAgent(ua);

        var formFactor = os switch
        {
            "iOS" => model == "iPad" ? FormFactor.Tablet : FormFactor.Phone,
            "iPadOS" => FormFactor.Tablet,
            _ when hints?.FormFactors?.Contains("Tablet") == true => FormFactor.Tablet,
            _ when hints?.Mobile == "?1" || ua.Contains("Mobile") => FormFactor.Phone,
            "Android" => FormFactor.Tablet, // Android without "Mobile" is a tablet
            _ => FormFactor.Desktop,
        };
        return new DeviceLabel(browser, browserVersion, os, osVersion, model, architecture, formFactor);
    }

    private static (string Browser, string? Version) BrowserFromUserAgent(string ua)
    {
        // Order matters: Edge, Opera and Samsung also say "Chrome", Chrome also says "Safari".
        foreach (var (pattern, name) in Browsers)
        {
            if (Regex.Match(ua, pattern) is { Success: true } m)
                return (name, m.Groups[1].Value);
        }
        if (ua.Contains("Safari/") && SafariVersion().Match(ua) is { Success: true } safari)
            return ("Safari", safari.Groups[1].Value);
        return ("Unknown browser", null);
    }

    private static readonly (string Pattern, string Name)[] Browsers =
    [
        (@"Edg(?:e|A|iOS)?/(\d+)", "Edge"),
        (@"(?:OPR|OPX|OPT)/(\d+)", "Opera"),
        (@"Vivaldi/(\d+)", "Vivaldi"),
        (@"SamsungBrowser/(\d+(?:\.\d+)?)", "Samsung Internet"),
        (@"(?:Firefox|FxiOS)/(\d+)", "Firefox"),
        (@"(?:Chrome|CriOS)/(\d+)", "Chrome"),
    ];

    private static (string Os, string? Version, string? Model) OsFromUserAgent(string ua)
    {
        if (IosVersion().Match(ua) is { Success: true } ios)
        {
            var model = ua.Contains("iPad") ? "iPad" : ua.Contains("iPod") ? "iPod" : "iPhone";
            var version = ios.Groups[1].Value.Replace('_', '.');
            return (model == "iPad" ? "iPadOS" : "iOS", version, model);
        }
        if (AndroidVersion().Match(ua) is { Success: true } android)
        {
            var model = android.Groups[2].Success ? android.Groups[2].Value.Trim() : null;
            // Reduced User-Agents say "K"; Firefox says "Mobile"/"Tablet" there.
            if (model is "K" or "Mobile" or "Tablet" or "wv" || model?.StartsWith("rv:") == true)
                model = null;
            return ("Android", android.Groups[1].Value, model);
        }
        // Frozen versions ("Windows NT 10.0", "Mac OS X 10_15_7") say nothing, so no version from those.
        return ua switch
        {
            _ when ua.Contains("Windows") => ("Windows", null, null),
            _ when ua.Contains("CrOS") => ("ChromeOS", null, null),
            // iPadOS 13+ says "Macintosh"; can't tell it from a Mac without more than the User-Agent.
            _ when ua.Contains("Mac OS X") || ua.Contains("Macintosh") => ("macOS", null, null),
            _ when ua.Contains("Linux") => ("Linux", null, null),
            _ => ("unknown OS", null, null),
        };
    }

    /// <summary>Sec-CH-UA-Platform-Version per OS. On Windows, 13 and up is Windows 11.</summary>
    private static string? PlatformVersion(string os, string? version)
    {
        if (version is null)
            return null;
        if (os == "Windows")
            return Major(version) is { } major && int.TryParse(major, out var m) && m > 0 ? (m >= 13 ? "11" : "10") : null;
        if (os == "Linux")
            return null; // the kernel version, not useful
        var parts = version.Split('.');
        return parts.Length >= 2 && parts[1] != "0" ? $"{parts[0]}.{parts[1]}" : parts[0];
    }

    private static string? ArchitectureFromUserAgent(string ua) => ua switch
    {
        _ when ua.Contains("aarch64") || ua.Contains("arm64") || ua.Contains("ARM64") => "arm 64-bit",
        _ when ua.Contains("x86_64") || ua.Contains("Win64") || ua.Contains("x64") || ua.Contains("WOW64") => "x86 64-bit",
        _ => null,
    };

    private static string BrandName(string brand) => brand switch
    {
        "Google Chrome" => "Chrome",
        "Microsoft Edge" => "Edge",
        "Opera GX" or "Opera" => "Opera",
        _ => brand,
    };

    private static string? Major(string? version) => version?.Split('.')[0];

    [GeneratedRegex(@"Version/(\d+(?:\.\d+)?)")]
    private static partial Regex SafariVersion();

    [GeneratedRegex(@"(?:iPhone|iPad|iPod).*? OS (\d+(?:_\d+)?)")]
    private static partial Regex IosVersion();

    [GeneratedRegex(@"Android (\d+(?:\.\d+)?)(?:; ([^;)]+?)(?: Build/[^;)]*)?)?[;)]")]
    private static partial Regex AndroidVersion();
}
