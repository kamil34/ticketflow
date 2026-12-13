using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Abstractions;
using TicketFlow.Domain.Events;
using TicketFlow.Domain.Tickets;

namespace TicketFlow.Application.Tickets;

public sealed record CalendarFile(string FileName, string Content);

/// <summary>"Add to calendar" for one of the current user's valid tickets (an .ics file, RFC 5545).</summary>
public sealed record GetTicketCalendarQuery(Guid TicketId);

internal sealed class GetTicketCalendarQueryHandler(IAppDbContext db, ICurrentUser currentUser, TimeProvider clock)
    : IQueryHandler<GetTicketCalendarQuery, CalendarFile>
{
    /// <summary>Events have no end time in TicketFlow; three hours is a sensible default for a calendar entry.</summary>
    internal static readonly TimeSpan AssumedDuration = TimeSpan.FromHours(3);

    public async Task<Result<CalendarFile>> Handle(GetTicketCalendarQuery query, CancellationToken cancellationToken)
    {
        var data = await db.Tickets.AsNoTracking()
            .Where(t => t.Id == query.TicketId && t.UserId == currentUser.UserId && t.TransferredAt == null)
            .Join(db.Events, t => t.EventId, e => e.Id, (t, e) => new { Ticket = t, Event = e })
            .SingleOrDefaultAsync(cancellationToken);
        if (data is null)
        {
            return TicketErrors.NotFound; // someone else's, passed on, or unknown - same answer
        }

        var e = data.Event;
        var content = new IcsWriter()
            .Line("BEGIN:VCALENDAR")
            .Line("VERSION:2.0")
            .Line("PRODID:-//TicketFlow//Tickets//EN")
            .Line("CALSCALE:GREGORIAN")
            .Line("METHOD:PUBLISH")
            .Line("BEGIN:VEVENT")
            // Stable per ticket: importing again updates the entry instead of adding a second one, and SEQUENCE
            // (the event's row version) tells the calendar it changed after an edit.
            .Property("UID", $"{data.Ticket.Id}@ticketflow")
            .Line($"SEQUENCE:{e.Version}")
            .Line($"DTSTAMP:{IcsWriter.Utc(clock.GetUtcNow())}")
            .Line($"DTSTART:{IcsWriter.Utc(e.StartsAt)}")
            .Line($"DTEND:{IcsWriter.Utc(e.StartsAt + AssumedDuration)}")
            .Property("SUMMARY", e.Title)
            .Property("LOCATION", e.Venue)
            .Property("DESCRIPTION", $"Seat {data.Ticket.SeatLabel}, ticket code {data.Ticket.Code}. Show the QR code from TicketFlow at the gate.")
            .Line($"STATUS:{(e.IsCancelled ? "CANCELLED" : "CONFIRMED")}")
            .Line("END:VEVENT")
            .Line("END:VCALENDAR")
            .ToString();

        return new CalendarFile($"ticketflow-{data.Ticket.SeatLabel}-{e.StartsAt:yyyyMMdd}.ics", content);
    }
}

/// <summary>Writes iCalendar lines: CRLF endings, text values escaped, lines folded at 75 octets.</summary>
internal sealed class IcsWriter
{
    private const int MaxLineOctets = 75;
    private readonly StringBuilder _text = new();

    public static string Utc(DateTimeOffset value) => value.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>A TEXT property: backslash, semicolon, comma and line breaks escaped (RFC 5545 3.3.11).</summary>
    public IcsWriter Property(string name, string value) => Line($"{name}:{Escape(value)}");

    public IcsWriter Line(string line)
    {
        // Fold by UTF-8 octets without splitting a character: continuation lines start with one space.
        var octets = 0;
        var limit = MaxLineOctets;
        foreach (var rune in line.EnumerateRunes())
        {
            var size = rune.Utf8SequenceLength;
            if (octets + size > limit)
            {
                _text.Append("\r\n ");
                octets = 0;
                limit = MaxLineOctets - 1; // the leading space counts
            }

            _text.Append(rune.ToString());
            octets += size;
        }

        _text.Append("\r\n");
        return this;
    }

    public override string ToString() => _text.ToString();

    internal static string Escape(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace(",", "\\,", StringComparison.Ordinal)
            .Replace("\r\n", "\\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Replace("\r", "\\n", StringComparison.Ordinal);
}
