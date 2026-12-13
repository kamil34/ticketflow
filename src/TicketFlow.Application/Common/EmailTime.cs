using System.Globalization;
using Microsoft.Extensions.Options;

namespace TicketFlow.Application.Common;

/// <summary>Times in e-mails: local time at the venues, with the offset, e.g. "2026-07-01 20:00 (UTC+02:00)".</summary>
internal sealed class EmailTime(IOptions<AppOptions> options)
{
    private readonly TimeZoneInfo _zone = TimeZoneInfo.FindSystemTimeZoneById(options.Value.TimeZone);

    public string Format(DateTimeOffset value) =>
        TimeZoneInfo.ConvertTime(value, _zone).ToString("yyyy-MM-dd HH:mm '(UTC'zzz')'", CultureInfo.InvariantCulture);
}
