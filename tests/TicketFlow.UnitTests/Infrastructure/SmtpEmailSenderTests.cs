using System.Net.Mail;
using TicketFlow.Infrastructure.Email;

namespace TicketFlow.UnitTests.Infrastructure;

public class SmtpEmailSenderTests
{
    [Theory]
    [InlineData("Seats are waiting for you: Rock\r\nNight", "Seats are waiting for you: Rock  Night")]
    [InlineData("Your tickets: Tab\there", "Your tickets: Tab here")]
    [InlineData("Your tickets: Jazz", "Your tickets: Jazz")]
    public void SingleLine_ReplacesControlCharactersWithSpaces(string subject, string expected)
    {
        var singleLine = SmtpEmailSender.SingleLine(subject);

        Assert.Equal(expected, singleLine);
        using var accepted = new MailMessage("a@ticketflow.local", "b@ticketflow.local", singleLine, "body"); // no exception
    }

    [Fact]
    public void MailMessage_RejectsSubjectWithLineBreak()
    {
        Assert.Throws<ArgumentException>(() => new MailMessage("a@ticketflow.local", "b@ticketflow.local", "Rock\r\nNight", "body"));
    }
}
