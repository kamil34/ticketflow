using TicketFlow.Domain.Audit;

namespace TicketFlow.UnitTests.Domain;

public class AuditEntryTests
{
    [Fact]
    public void Record_KeepsTextThatFits()
    {
        var details = new string('a', AuditEntry.DetailsMaxLength);

        Assert.Equal(details, Record(details).Details);
    }

    [Fact]
    public void Record_CutsTooLongText()
    {
        var entry = Record(new string('a', AuditEntry.DetailsMaxLength + 1));

        Assert.Equal(AuditEntry.DetailsMaxLength, entry.Details.Length);
        Assert.EndsWith("a…", entry.Details);
    }

    [Fact]
    public void Record_DoesNotSplitASurrogatePair()
    {
        var entry = Record(new string('a', AuditEntry.DetailsMaxLength - 2) + "😀😀");

        Assert.EndsWith("a…", entry.Details);
        Assert.DoesNotContain(entry.Details, char.IsSurrogate);
    }

    private static AuditEntry Record(string details) =>
        AuditEntry.Record(Guid.NewGuid(), AuditActions.EventUpdated, Guid.NewGuid(), details, "10.0.0.1", DateTimeOffset.UnixEpoch);
}
