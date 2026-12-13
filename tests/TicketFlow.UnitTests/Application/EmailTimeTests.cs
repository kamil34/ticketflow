using Microsoft.Extensions.Options;
using TicketFlow.Application.Common;

namespace TicketFlow.UnitTests.Application;

public class EmailTimeTests
{
    [Theory]
    [InlineData("2026-07-01T18:00:00+00:00", "2026-07-01 20:00 (UTC+02:00)")] // summer
    [InlineData("2026-12-01T18:00:00+00:00", "2026-12-01 19:00 (UTC+01:00)")] // winter
    [InlineData("2026-12-31T23:30:00+00:00", "2027-01-01 00:30 (UTC+01:00)")] // the next day in Warsaw
    [InlineData("2026-10-25T00:30:00+00:00", "2026-10-25 02:30 (UTC+02:00)")] // the hour that happens twice: the offset tells which
    [InlineData("2026-10-25T01:30:00+00:00", "2026-10-25 02:30 (UTC+01:00)")]
    [InlineData("2026-07-01T14:00:00-04:00", "2026-07-01 20:00 (UTC+02:00)")] // whatever offset it comes with
    public void Format_ShowsLocalTimeWithTheOffset(string value, string expected) =>
        Assert.Equal(expected, new EmailTime(Options.Create(new AppOptions())).Format(DateTimeOffset.Parse(value, System.Globalization.CultureInfo.InvariantCulture)));
}
