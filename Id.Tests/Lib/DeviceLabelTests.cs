using System.Net;
using Id.Lib.Sessions;
using Microsoft.AspNetCore.Http;

namespace Id.Tests.Lib;

public class DeviceLabelTests
{
    [Theory]
    [InlineData("Mozilla/5.0 (X11; Linux x86_64; rv:140.0) Gecko/20100101 Firefox/140.0", "Firefox 140 on Linux", FormFactor.Desktop)]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Safari/537.36 Edg/142.0.0.0", "Edge 142 on Windows", FormFactor.Desktop)]
    [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Safari/537.36", "Chrome 142 on Windows", FormFactor.Desktop)]
    [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Safari/605.1.15", "Safari 18.1 on macOS", FormFactor.Desktop)]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1", "Safari 18.1 on iOS 18.1", FormFactor.Phone)]
    [InlineData("Mozilla/5.0 (iPad; CPU OS 17_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/142.0.0.0 Mobile/15E148 Safari/604.1", "Chrome 142 on iPadOS 17.6", FormFactor.Tablet)]
    [InlineData("Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Mobile Safari/537.36", "Chrome 142 on Android 10", FormFactor.Phone)]
    [InlineData("Mozilla/5.0 (Linux; Android 14; SM-X710) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Safari/537.36", "Chrome 142 on Android 14", FormFactor.Tablet)]
    [InlineData("Mozilla/5.0 (Android 15; Mobile; rv:146.0) Gecko/146.0 Firefox/146.0", "Firefox 146 on Android 15", FormFactor.Phone)]
    [InlineData("curl/8.5.0", "Unknown browser on unknown OS", FormFactor.Desktop)]
    public void Describes_common_user_agents(string userAgent, string expected, FormFactor formFactor)
    {
        var label = DeviceLabel.From(userAgent)!;
        Assert.Equal(expected, label.ToString());
        Assert.Equal(formFactor, label.FormFactor);
    }

    [Theory]
    [InlineData("Mozilla/5.0 (Linux; Android 15; Pixel 9) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Mobile Safari/537.36", "Pixel 9")]
    [InlineData("Mozilla/5.0 (Linux; Android 13; SM-S918B Build/TP1A.220624.014) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/23.0 Chrome/115.0.0.0 Mobile Safari/537.36", "SM-S918B")]
    [InlineData("Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/142.0.0.0 Mobile Safari/537.36", null)]
    [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 18_1 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.1 Mobile/15E148 Safari/604.1", "iPhone")]
    public void Takes_the_model_from_the_user_agent_when_there(string userAgent, string? model) =>
        Assert.Equal(model, DeviceLabel.From(userAgent)!.Model);

    [Fact]
    public void Client_hints_give_the_real_brand_os_version_and_model()
    {
        // Brave on Windows 11 has a plain Chrome User-Agent with the frozen "Windows NT 10.0".
        var ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36";
        var hints = new ClientHints(
            Brands: "\"Brave\";v=\"143\", \"Chromium\";v=\"143\", \"Not A(Brand\";v=\"24\"",
            FullVersionList: "\"Brave\";v=\"143.1.85.111\", \"Chromium\";v=\"143.0.7499.40\", \"Not A(Brand\";v=\"24.0.0.0\"",
            Platform: "\"Windows\"",
            PlatformVersion: "\"19.0.0\"",
            Model: "\"\"",
            Mobile: "?0",
            Arch: "\"x86\"",
            Bitness: "\"64\"",
            FormFactors: "\"Desktop\"");

        var label = DeviceLabel.From(ua, hints)!;

        Assert.Equal("Brave 143 on Windows 11", label.ToString());
        Assert.Null(label.Model);
        Assert.Equal("x86 64-bit", label.Architecture);
        Assert.Equal(FormFactor.Desktop, label.FormFactor);
    }

    [Fact]
    public void Client_hints_name_the_android_model_the_user_agent_hides()
    {
        var ua = "Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Mobile Safari/537.36";
        var hints = new ClientHints("\"Google Chrome\";v=\"143\", \"Chromium\";v=\"143\", \"Not_A Brand\";v=\"99\"",
            null, "\"Android\"", "\"16.0.0\"", "\"Pixel 8\"", "?1", null, null, null);

        var label = DeviceLabel.From(ua, hints)!;

        Assert.Equal("Chrome 143 on Android 16", label.ToString());
        Assert.Equal("Pixel 8", label.Model);
        Assert.Equal(FormFactor.Phone, label.FormFactor);
    }

    [Theory]
    [InlineData("\"Not_A Brand\";v=\"8\", \"Chromium\";v=\"120\", \"Microsoft Edge\";v=\"120\"", "Microsoft Edge")]
    [InlineData("\"Chromium\";v=\"143\", \"Not A(Brand\";v=\"24\"", "Chromium")]
    [InlineData("\"Not)A;Brand\";v=\"99\"", null)]
    public void Brand_skips_grease_and_plain_chromium(string list, string? expected) =>
        Assert.Equal(expected, ClientHints.Brand(list)?.Name);

    [Fact]
    public void Requests_without_hints_give_none()
    {
        var headers = new HeaderDictionary { ["User-Agent"] = "Firefox" };
        Assert.Null(ClientHints.From(headers));

        headers["Sec-CH-UA-Platform"] = "\"Linux\"";
        Assert.Equal("\"Linux\"", ClientHints.From(headers)!.Platform);
    }

    [Fact]
    public void No_user_agent_gives_no_label() => Assert.Null(DeviceLabel.From(" "));

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.20.0.5", true)]
    [InlineData("192.168.1.10", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("fd12:3456::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("172.32.0.1", false)]
    [InlineData("2001:4860:4860::8888", false)]
    public void Knows_private_addresses(string ip, bool isPrivate) =>
        Assert.Equal(isPrivate, IpLocator.IsPrivate(IPAddress.Parse(ip)));
}
