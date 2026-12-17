using System.Net;
using System.Net.Sockets;
using MaxMind.Db;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Id.Lib.Sessions;

/// <summary>Where an IP address is, as far as the free databases know (city level, often off by a bit).</summary>
public sealed record IpLocation(
    bool Private,
    string? City,
    string? Region,
    string? Country,
    string? CountryCode,
    double? Latitude,
    double? Longitude,
    long? Asn,
    string? Network)
{
    public static readonly IpLocation LocalNetwork = new(true, null, null, null, null, null, null, null, null);

    /// <summary>"Oslo, Norway", "Local network", or null when nothing is known.</summary>
    public string? Place => Private
        ? "Local network"
        : string.Join(", ", new[] { City, Country }.Where(s => !string.IsNullOrEmpty(s))) is { Length: > 0 } s ? s : null;

    public string? MapUrl => Latitude is { } lat && Longitude is { } lon
        ? FormattableString.Invariant($"https://www.openstreetmap.org/?mlat={lat}&mlon={lon}#map=11/{lat}/{lon}")
        : null;
}

public sealed class GeoIpOptions
{
    /// <summary>
    /// Folder with <c>dbip-city-lite.mmdb</c> and <c>dbip-asn-lite.mmdb</c> (DB-IP Lite, CC BY 4.0,
    /// https://db-ip.com). Relative to the content root. Without the files there's no location, only the IP.
    /// </summary>
    public string Directory { get; set; } = "geoip";
}

/// <summary>
/// Looks up IP addresses in the DB-IP Lite databases (MaxMind DB format), offline. The files are opened
/// once, memory-mapped, and shared. Missing files are not an error: lookups return only whether the
/// address is private.
/// </summary>
public sealed class IpLocator : IDisposable
{
    public const string CityFile = "dbip-city-lite.mmdb";
    public const string AsnFile = "dbip-asn-lite.mmdb";

    private readonly Reader? _city;
    private readonly Reader? _asn;

    public IpLocator(IOptions<GeoIpOptions> options, IHostEnvironment env, ILogger<IpLocator> logger)
    {
        var dir = Path.Combine(env.ContentRootPath, options.Value.Directory);
        _city = Open(Path.Combine(dir, CityFile), logger);
        _asn = Open(Path.Combine(dir, AsnFile), logger);
    }

    private static Reader? Open(string path, ILogger logger)
    {
        if (!File.Exists(path))
        {
            logger.LogInformation("No IP database at {Path}; devices show no location.", path);
            return null;
        }
        try
        {
            var reader = new Reader(path, FileAccessMode.MemoryMapped);
            logger.LogInformation("IP database {Path}: {Type}, built {Built:yyyy-MM-dd}.", path,
                reader.Metadata.DatabaseType, reader.Metadata.BuildDate);
            return reader;
        }
        catch (Exception ex) when (ex is InvalidDatabaseException or IOException)
        {
            logger.LogWarning(ex, "IP database {Path} could not be opened.", path);
            return null;
        }
    }

    public IpLocation? Locate(string? ip)
    {
        if (!IPAddress.TryParse(ip, out var address))
            return null;
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IsPrivate(address))
            return IpLocation.LocalNetwork;

        var city = Find(_city, address);
        var asn = Find(_asn, address);
        if (city is null && asn is null)
            return null;

        var location = Get(city, "location");
        return new IpLocation(
            Private: false,
            City: Name(Get(city, "city")),
            Region: Name((Get(city, "subdivisions") as IList<object>)?.FirstOrDefault()),
            Country: Name(Get(city, "country")),
            CountryCode: Get(Get(city, "country"), "iso_code") as string,
            Latitude: Number(Get(location, "latitude")),
            Longitude: Number(Get(location, "longitude")),
            Asn: Get(asn, "autonomous_system_number") is { } n ? Convert.ToInt64(n) : null,
            Network: Get(asn, "autonomous_system_organization") as string);
    }

    /// <summary>Loopback, RFC 1918, carrier-grade NAT, link-local and IPv6 unique-local addresses.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (IPAddress.IsLoopback(address))
            return true;
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] is >= 64 and <= 127);
        }
        return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal;
    }

    private static Dictionary<string, object>? Find(Reader? reader, IPAddress address)
    {
        try
        {
            return reader?.Find<Dictionary<string, object>>(address);
        }
        catch (InvalidDatabaseException)
        {
            return null;
        }
    }

    private static object? Get(object? node, string key) =>
        node is IDictionary<string, object> d && d.TryGetValue(key, out var v) ? v : null;

    private static string? Name(object? node) => Get(Get(node, "names"), "en") as string;

    private static double? Number(object? value) => value is null ? null : Convert.ToDouble(value);

    public void Dispose()
    {
        _city?.Dispose();
        _asn?.Dispose();
    }
}
