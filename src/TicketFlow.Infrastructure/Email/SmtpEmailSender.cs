using System.Net.Mail;
using Microsoft.Extensions.Options;
using TicketFlow.Application.Abstractions;
using TicketFlow.Domain.Users;

namespace TicketFlow.Infrastructure.Email;

public sealed class SmtpOptions
{
    public const string SectionName = "Smtp";
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 1025;
    public string From { get; set; } = "tickets@ticketflow.local";
}

/// <summary>Locally points at Mailpit (docker compose), so e-mails can be inspected at http://localhost:8025.</summary>
internal sealed class SmtpEmailSender(IOptions<SmtpOptions> options) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string htmlBody, CancellationToken cancellationToken)
    {
        if (User.IsDeletedAddress(to))
        {
            return; // the account was deleted before this message was handled
        }

        var settings = options.Value;
        using var client = new SmtpClient(settings.Host, settings.Port);
        using var message = new MailMessage(settings.From, to, SingleLine(subject), htmlBody) { IsBodyHtml = true };
        await client.SendMailAsync(message, cancellationToken);
    }

    /// <summary>
    /// MailMessage rejects a subject with line breaks. Subjects contain event titles, and events created before
    /// titles were validated may still have them, so every sender gets a single-line subject here.
    /// </summary>
    internal static string SingleLine(string subject) =>
        string.Concat(subject.Select(c => char.IsControl(c) ? ' ' : c));
}
