namespace UniversalAIWorkbench.Application.Notifications;

/// <summary>What happened, so a recipient can tell an interruption from an outcome.</summary>
public enum NotificationKind
{
    /// <summary>A high-risk action is waiting for a person.</summary>
    ApprovalRequested = 0,

    /// <summary>Nobody decided in time, and it was escalated.</summary>
    ApprovalEscalated = 1,

    /// <summary>Nobody decided in time, and the run was closed.</summary>
    ApprovalExpired = 2,

    /// <summary>An agent asked the requester a question and is waiting.</summary>
    QuestionAsked = 3
}

/// <summary>
/// Something a person should be told about.
/// </summary>
/// <param name="Recipient">
/// A user id, or a role name when the recipient is "whoever can approve". The sender decides how
/// to resolve it; the platform does not keep an address book.
/// </param>
/// <param name="Subject">One line. Assume it is all that gets read.</param>
/// <param name="Body">
/// Context, deliberately without the thing being decided.
/// </param>
/// <param name="Link">Where to go to act on it. The whole point of the message.</param>
public sealed record Notification(
    string TenantId,
    string Recipient,
    NotificationKind Kind,
    string Subject,
    string Body,
    string Link);

/// <summary>
/// Tells somebody that the platform is waiting on them.
///
/// This exists because an approval queue nobody looks at is not a control. A run that suspends for
/// a person and is never mentioned to that person sits there until it expires - and the timeout
/// sweep then closes it correctly, having achieved nothing for anybody.
///
/// **A notification never carries the payload.** Not the arguments, not the answer, not the
/// retrieved documents. It says what kind of thing is waiting, on which run, and where to go and
/// look. This is the same rule the audit trail follows, and for the same reason: those values are
/// the sensitive part, and a message is the least controlled place they could end up - forwarded,
/// quoted in a reply, sitting in a channel with a different membership than the capability had.
/// The recipient follows the link and sees the arguments behind the platform's own authorization.
///
/// Delivery must never fail the thing it is reporting. An approval that was recorded and then
/// failed because a webhook was down would be a notification system deciding whether work happens.
/// </summary>
public interface INotificationSender
{
    Task SendAsync(Notification notification, CancellationToken cancellationToken);
}
