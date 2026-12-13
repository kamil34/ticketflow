namespace TicketFlow.Application.Common;

public sealed class AppOptions
{
    public const string SectionName = "App";

    /// <summary>Public URL of the web app, used in links sent by e-mail.</summary>
    public string PublicWebUrl { get; set; } = "http://localhost:8080";

    /// <summary>IANA time zone of the venues, for the times in e-mails.</summary>
    public string TimeZone { get; set; } = "Europe/Warsaw";
}
