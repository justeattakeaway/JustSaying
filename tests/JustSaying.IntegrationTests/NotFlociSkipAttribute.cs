using JustSaying.TestingFramework;

namespace JustSaying.IntegrationTests;

/// <summary>
/// Skips the test when running against the floci emulator, for behaviour floci does not support.
/// </summary>
public sealed class NotFlociSkipAttribute(string reason)
    : SkipAttribute($"This test is not supported by floci: {reason}")
{
    public override Task<bool> ShouldSkip(TestRegisteredContext context)
        => Task.FromResult(TestEnvironment.UseFloci);
}
