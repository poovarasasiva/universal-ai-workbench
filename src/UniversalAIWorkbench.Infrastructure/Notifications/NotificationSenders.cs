using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using UniversalAIWorkbench.Application.Configuration;
using UniversalAIWorkbench.Application.Notifications;

namespace UniversalAIWorkbench.Infrastructure.Notifications;

/// <summary>
/// Writes the notification to the log, and that is the whole of it.
///
/// The default, and not a placeholder. This platform is meant to run on a laptop with no hosted
/// services, where the person who would receive an email is the person watching the console. A
/// structured log line at warning level is a real channel there, and it is one that works with
/// whatever log aggregation a hosted deployment already has.
///
/// It is also the fallback when a webhook is configured and failing, so something is always
/// recorded even when nothing can be delivered.
/// </summary>
public sealed class LoggingNotificationSender : INotificationSender
{
    private readonly ILogger<LoggingNotificationSender> _logger;

    public LoggingNotificationSender(ILogger<LoggingNotificationSender> logger) => _logger = logger;

    public Task SendAsync(Notification notification, CancellationToken cancellationToken)
    {
        // Warning, not information: every one of these means the platform has stopped and is
        // waiting for a person. At information level it would be indistinguishable from the
        // ordinary chatter of a working system, which is the same as not sending it.
        _logger.LogWarning(
            "Waiting on a person - {Kind} for {Recipient} in {TenantId}: {Subject} ({Link})",
            notification.Kind,
            notification.Recipient,
            notification.TenantId,
            notification.Subject,
            notification.Link);

        return Task.CompletedTask;
    }
}

/// <summary>
/// Posts to an incoming webhook, the shape Slack and Teams both accept.
///
/// Opt-in, and configured by an administrator rather than chosen at runtime. That distinction is
/// the security of it: a URL a model or a request could influence would make this a way to send
/// the platform's own network requests wherever an attacker liked, and the fact that the body
/// carries no payload would stop mattering the moment the destination was theirs to pick.
///
/// Failure is logged and swallowed. The alternative - letting a webhook timeout fail the approval
/// that triggered it - would put an outbound HTTP call in the path of whether work happens.
/// </summary>
public sealed class WebhookNotificationSender : INotificationSender
{
    private readonly HttpClient _http;
    private readonly IOptionsMonitor<NotificationOptions> _options;
    private readonly INotificationSender _fallback;
    private readonly ILogger<WebhookNotificationSender> _logger;

    public WebhookNotificationSender(
        HttpClient http,
        IOptionsMonitor<NotificationOptions> options,
        LoggingNotificationSender fallback,
        ILogger<WebhookNotificationSender> logger)
    {
        _http = http;
        _options = options;
        _fallback = fallback;
        _logger = logger;
    }

    public async Task SendAsync(Notification notification, CancellationToken cancellationToken)
    {
        // Logged whatever happens next, so the record does not depend on a third party being up.
        await _fallback.SendAsync(notification, cancellationToken).ConfigureAwait(false);

        var url = _options.CurrentValue.WebhookUrl;

        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        try
        {
            // The text is the subject and the link. The body stays out of it deliberately - see
            // INotificationSender - because a chat channel has a different membership than the
            // capability had, and a forwarded message has none at all.
            var payload = new
            {
                text = $"{notification.Subject}\n{notification.Body}\n{notification.Link}"
            };

            using var response = await _http
                .PostAsJsonAsync(url, payload, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning(
                    "The notification webhook answered {Status}. The notification was logged instead.",
                    (int)response.StatusCode);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never rethrown. A notification failing must not fail the approval it was about.
            _logger.LogWarning(ex, "The notification webhook could not be reached.");
        }
    }
}
