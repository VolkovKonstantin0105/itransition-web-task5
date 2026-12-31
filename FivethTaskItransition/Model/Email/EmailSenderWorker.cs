using System.Net;
using System.Net.Mail;

sealed class EmailSenderWorker(EmailVerificationQueue queue, IConfiguration config, ILogger<EmailSenderWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var job = await queue.DequeueAsync(stoppingToken);
            try
            {
                string? host = config["Smtp:Host"];
                if (string.IsNullOrWhiteSpace(host))
                {
                    logger.LogInformation("Verify link for {Email}: {Url}", job.ToEmail, job.VerifyUrl);
                    continue;
                }

                int port = config.GetValue<int>("Smtp:Port", 587);
                string? user = config["Smtp:User"];
                string? pass = config["Smtp:Password"];
                string from = config["Smtp:From"] ?? user ?? "name@example.com";

                using var client = new SmtpClient(host, port)
                {
                    EnableSsl = true
                };
                if (!string.IsNullOrWhiteSpace(user))
                {
                    client.Credentials = new NetworkCredential(user, pass);
                }

                using var mail = new MailMessage(from, job.ToEmail)
                {
                    Subject = "Подтверждение регистрации",
                    Body = $"Здравствуйте, {job.Name}! Перейдите по ссылке для подтверждения e-mail: {job.VerifyUrl}",
                    IsBodyHtml = false
                };

                await client.SendMailAsync(mail, stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, job.ToEmail);
            }
        }
    }
}