namespace Billing.Application.Payments;

/// <summary>Defines storage limits for subscription change journal requests.</summary>
internal static class SubscriptionChangeJournalLimits
{
    /// <summary>The maximum number of UTF-16 characters in a journaled request.</summary>
    internal const int MaximumRequestLength = 16000;
}
