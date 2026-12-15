using System.Text.RegularExpressions;

namespace TicketFlow.Application.Common;

/// <summary>
/// "Chrome, macOS" from a User-Agent header, the same rules as the web app's describeDevice. Only fixed words come out:
/// the header is whatever a client sends, so it never goes into an e-mail as it is.
/// </summary>
public static partial class DeviceNames
{
    public const string Unknown = "an unknown device";

    // Order matters: Edge and Opera also say "Chrome", Chrome also says "Safari", Android also says "Linux".
    private static readonly (Regex Pattern, string Name)[] Browsers =
    [
        (Edge(), "Edge"), (Opera(), "Opera"), (Firefox(), "Firefox"), (Chrome(), "Chrome"), (Safari(), "Safari"),
    ];

    private static readonly (Regex Pattern, string Name)[] Systems =
    [
        (IPhone(), "iPhone"), (IPad(), "iPad"), (Android(), "Android"), (Windows(), "Windows"), (MacOs(), "macOS"),
        (ChromeOs(), "ChromeOS"), (Linux(), "Linux"),
    ];

    public static string Describe(string? userAgent)
    {
        if (string.IsNullOrWhiteSpace(userAgent))
        {
            return Unknown;
        }

        var parts = new[] { Find(Browsers, userAgent), Find(Systems, userAgent) }.OfType<string>().ToList();
        return parts.Count == 0 ? Unknown : string.Join(", ", parts);
    }

    private static string? Find((Regex Pattern, string Name)[] list, string userAgent) =>
        list.FirstOrDefault(x => x.Pattern.IsMatch(userAgent)).Name;

    [GeneratedRegex(@"Edg(e|A|iOS)?/")] private static partial Regex Edge();
    [GeneratedRegex("OPR/")] private static partial Regex Opera();
    [GeneratedRegex("(Firefox|FxiOS)/")] private static partial Regex Firefox();
    [GeneratedRegex("(Chrome|CriOS)/")] private static partial Regex Chrome();
    [GeneratedRegex("Safari/")] private static partial Regex Safari();
    [GeneratedRegex("iPhone")] private static partial Regex IPhone();
    [GeneratedRegex("iPad")] private static partial Regex IPad();
    [GeneratedRegex("Android")] private static partial Regex Android();
    [GeneratedRegex("Windows")] private static partial Regex Windows();
    [GeneratedRegex("Mac OS X|Macintosh")] private static partial Regex MacOs();
    [GeneratedRegex("CrOS")] private static partial Regex ChromeOs();
    [GeneratedRegex("Linux")] private static partial Regex Linux();
}
