using System.Globalization;
using System.Net;
using System.Net.Mail;
using RepairApi.Models;

namespace RepairApi.Services;

/// <summary>
/// Sends real confirmation emails via SMTP when SMTP_* environment variables are configured.
/// </summary>
public class EmailService
{
    private readonly string? _host;
    private readonly int _port;
    private readonly string? _user;
    private readonly string? _pass;
    private readonly string? _from;

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(_host) &&
        !string.IsNullOrWhiteSpace(_user) &&
        !string.IsNullOrWhiteSpace(_pass);

    public EmailService()
    {
        _host = Environment.GetEnvironmentVariable("SMTP_HOST")?.Trim();
        _port = int.TryParse(Environment.GetEnvironmentVariable("SMTP_PORT"), out var p) ? p : 587;
        _user = Environment.GetEnvironmentVariable("SMTP_USER")?.Trim();
        _pass = Environment.GetEnvironmentVariable("SMTP_PASS");
        var envFrom = Environment.GetEnvironmentVariable("SMTP_FROM")?.Trim();
        _from = string.IsNullOrWhiteSpace(envFrom) ? _user : envFrom;
    }

    // Best-effort alert to the technician who was chosen (or auto-picked) for a request.
    // The technician always sees the job on their dashboard even when email cannot be sent.
    public async Task<EmailNotificationStatus> SendTechnicianAssignmentAsync(RepairRequestRecord ticket, string techName, string? techEmail)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(techEmail))
        {
            return new EmailNotificationStatus(false, "Technician email alert skipped (SMTP or technician email not set).");
        }

        try
        {
            using var client = new SmtpClient(_host!, _port)
            {
                EnableSsl = true,
                Timeout = 8000,
                Credentials = new NetworkCredential(_user, _pass)
            };

            var custPhone = string.IsNullOrWhiteSpace(ticket.CustomerPhone) ? "not provided" : ticket.CustomerPhone;
            var custAddress = string.IsNullOrWhiteSpace(ticket.CustomerAddress) ? "not provided" : ticket.CustomerAddress;

            using var message = new MailMessage(_from!, techEmail)
            {
                Subject = $"New repair request {ticket.Id}: {ticket.DeviceType} - {ticket.IssueLabel}",
                Body = $"""
                    Hello {techName},

                    A customer has requested your service on Repair Instead of Replace.

                    - Ticket ID: {ticket.Id}
                    - Customer: {ticket.CustomerName} ({ticket.CustomerEmail})
                    - Customer phone: {custPhone}
                    - Customer address: {custAddress}
                    - Device: {ticket.DeviceType} ({ticket.DeviceModel})
                    - Issue: {ticket.IssueLabel}
                    - Priority: {ticket.Urgency}
                    - Problem described by customer:
                    {ticket.Description}

                    Sign in to your technician dashboard to see all your assigned requests.

                    Repair Instead of Replace Team
                    """
            };

            await client.SendMailAsync(message);
            return new EmailNotificationStatus(true, $"Technician alert sent to {techEmail}.");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Technician email for {ticket.Id} failed: {ex.Message}");
            return new EmailNotificationStatus(false, "Technician email alert could not be sent.");
        }
    }

    public async Task<EmailNotificationStatus> SendTicketConfirmationAsync(RepairRequestRecord ticket)
    {
        if (!IsConfigured)
        {
            return new EmailNotificationStatus(
                false,
                "Email confirmation skipped (configure SMTP_HOST, SMTP_USER, and SMTP_PASS in backend/.env to enable real emails)."
            );
        }

        try
        {
            var inrCulture = new CultureInfo("en-IN");
            var minFormatted = ticket.EstMin.ToString("C0", inrCulture);
            var maxFormatted = ticket.EstMax.ToString("C0", inrCulture);
            var replaceFormatted = ticket.ReplaceCost.ToString("C0", inrCulture);

            using var client = new SmtpClient(_host!, _port)
            {
                EnableSsl = true,
                Timeout = 8000,
                Credentials = new NetworkCredential(_user, _pass)
            };

            using var message = new MailMessage(_from!, ticket.CustomerEmail)
            {
                Subject = $"Repair Request Confirmed: {ticket.Id} ({ticket.DeviceType})",
                Body = $"""
                    Hello {ticket.CustomerName},

                    Thank you for choosing Repair Instead of Replace!

                    Your repair request has been logged in our system:
                    - Ticket ID: {ticket.Id}
                    - Device: {ticket.DeviceType} ({ticket.DeviceModel})
                    - Issue: {ticket.IssueLabel}
                    - Priority: {ticket.Urgency}
                    - Estimated Repair Cost: {minFormatted} – {maxFormatted} (vs {replaceFormatted} replacement)
                    - Estimated CO2 Saved: {ticket.Co2SavedKg} kg

                    Current Status: {ticket.Status}

                    Warm regards,
                    Repair Instead of Replace Team
                    """
            };

            await client.SendMailAsync(message);
            return new EmailNotificationStatus(true, $"Confirmation email sent to {ticket.CustomerEmail}.");
        }
        catch (Exception ex)
        {
            // Log the detail on the server only; do not show mail server errors to the public
            Console.Error.WriteLine($"Email for {ticket.Id} failed: {ex.Message}");
            return new EmailNotificationStatus(false, "Ticket saved, but the confirmation email could not be sent.");
        }
    }
}
