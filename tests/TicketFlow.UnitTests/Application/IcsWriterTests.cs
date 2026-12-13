using System.Text;
using TicketFlow.Application.Tickets;

namespace TicketFlow.UnitTests.Application;

public class IcsWriterTests
{
    [Fact]
    public void TextValues_AreEscaped()
    {
        Assert.Equal(@"a\\b\;c\,d\ne", IcsWriter.Escape("a\\b;c,d\ne"));
    }

    [Fact]
    public void LongLines_AreFoldedAt75Octets_WithoutSplittingAPolishLetter()
    {
        var text = new IcsWriter().Property("SUMMARY", string.Concat(Enumerable.Repeat("Żółć ", 40))).ToString();

        var lines = text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.True(lines.Length > 1);
        Assert.All(lines, l => Assert.True(Encoding.UTF8.GetByteCount(l) <= 75, $"{Encoding.UTF8.GetByteCount(l)} octets"));
        Assert.All(lines.Skip(1), l => Assert.StartsWith(" ", l));
        // Unfolding (remove CRLF + one space) gives the original line back.
        Assert.Equal("SUMMARY:" + string.Concat(Enumerable.Repeat("Żółć ", 40)), text.Replace("\r\n ", "", StringComparison.Ordinal).TrimEnd('\r', '\n'));
    }

    [Fact]
    public void Times_AreWrittenInUtc()
    {
        Assert.Equal("20301231T230000Z", IcsWriter.Utc(new DateTimeOffset(2031, 1, 1, 0, 0, 0, TimeSpan.FromHours(1))));
    }
}
