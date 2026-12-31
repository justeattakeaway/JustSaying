using JustSaying.Fluent;

namespace JustSaying.UnitTests.Fluent;

/// <summary>
/// Publications that target one topic or queue (such as a CloudEvents registration's <c>T</c> and
/// <c>CloudEvent&lt;T&gt;</c> publications) share its startup: the first to register owns the resource,
/// and its startup runs once however many publications await it.
/// </summary>
public class WhenSharingAPublicationStartup
{
    private sealed class Resource;

    [Test]
    public async Task The_First_Registration_Owns_The_Resource_And_Its_Startup_Runs_Once()
    {
        var shared = new SharedPublicationStartup();
        var firstRuns = 0;
        var secondRuns = 0;
        var first = new Resource();

        var (firstResource, firstStartup) = shared.GetOrAdd("topic:orders", first, _ => { firstRuns++; return Task.CompletedTask; });
        var (secondResource, secondStartup) = shared.GetOrAdd("topic:orders", new Resource(), _ => { secondRuns++; return Task.CompletedTask; });

        await firstStartup(CancellationToken.None);
        await secondStartup(CancellationToken.None);

        firstResource.ShouldBeSameAs(first);
        secondResource.ShouldBeSameAs(first);
        firstRuns.ShouldBe(1);
        secondRuns.ShouldBe(0);
        shared.Count.ShouldBe(1);
    }

    [Test]
    public async Task Different_Resources_Each_Start()
    {
        var shared = new SharedPublicationStartup();
        var runs = new List<string>();

        var (_, orders) = shared.GetOrAdd("topic:orders", new Resource(), _ => { runs.Add("orders"); return Task.CompletedTask; });
        var (_, parcels) = shared.GetOrAdd("topic:parcels", new Resource(), _ => { runs.Add("parcels"); return Task.CompletedTask; });

        await orders(CancellationToken.None);
        await parcels(CancellationToken.None);

        runs.ShouldBe(["orders", "parcels"]);
        shared.Count.ShouldBe(2);
    }

    [Test]
    public async Task Concurrent_Callers_Await_The_Same_Startup()
    {
        var shared = new SharedPublicationStartup();
        var runs = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var (_, startup) = shared.GetOrAdd("queue:orders", new Resource(), async _ =>
        {
            Interlocked.Increment(ref runs);
            await release.Task;
        });

        var first = startup(CancellationToken.None);
        var second = startup(CancellationToken.None);
        release.SetResult();
        await Task.WhenAll(first, second);

        runs.ShouldBe(1);
    }

    [Test]
    public async Task A_Failed_Startup_Runs_Again_When_Next_Awaited()
    {
        var shared = new SharedPublicationStartup();
        var attempts = 0;

        var (_, startup) = shared.GetOrAdd("topic:orders", new Resource(), _ =>
            ++attempts == 1 ? Task.FromException(new InvalidOperationException("transient")) : Task.CompletedTask);

        await Should.ThrowAsync<InvalidOperationException>(() => startup(CancellationToken.None));
        await startup(CancellationToken.None);
        await startup(CancellationToken.None);

        attempts.ShouldBe(2);
    }
}
