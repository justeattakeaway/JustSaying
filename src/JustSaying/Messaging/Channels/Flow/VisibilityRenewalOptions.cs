namespace JustSaying.Messaging.Channels.Flow;

/// <summary>
/// Whether a subscription group renews the visibility of the messages it holds, and for how long.
/// </summary>
internal sealed class VisibilityRenewalOptions(bool enabled, TimeSpan maxDuration)
{
    public static VisibilityRenewalOptions Disabled { get; } = new(false, TimeSpan.Zero);

    public bool Enabled { get; } = enabled;

    public TimeSpan MaxDuration { get; } = maxDuration;
}
