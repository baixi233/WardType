using WardType.App.Services;
using Xunit;

namespace WardType.Tests;

/// <summary>
/// A second launch must never become a second instance: on macOS the bundle executable can be started
/// directly while LaunchServices already runs one, and two instances each own their own bw serve child,
/// which is how the user ended up with two windows holding different vault state.
/// </summary>
[Collection("GlobalI18n")]
public sealed class SingleInstanceLeaseTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("wt-instance-").FullName;

    private string MutexName { get; } = "WardType.Tests.Instance." + Guid.NewGuid().ToString("N");

    [Fact]
    public async Task Second_Acquisition_Fails_While_The_First_Is_Held()
    {
        using var first = SingleInstanceLease.TryAcquire(MutexName, _directory, waitForExit: false);
        Assert.NotNull(first);

        // A mutex is re-entrant for the owning thread, so the competing launch must come from another one.
        SingleInstanceLease? competing = null;
        var thread = new Thread(() => competing = SingleInstanceLease.TryAcquire(MutexName, _directory, waitForExit: false));
        thread.Start();
        thread.Join();

        Assert.Null(competing);
        await Task.CompletedTask;
    }

    [Fact]
    public void Lease_Is_Available_Again_After_The_First_Process_Exits()
    {
        var first = SingleInstanceLease.TryAcquire(MutexName, _directory, waitForExit: false);
        Assert.NotNull(first);
        first!.Dispose();

        using var second = SingleInstanceLease.TryAcquire(MutexName, _directory, waitForExit: false);
        Assert.NotNull(second);
    }

    [Fact]
    public void Waiting_Launch_Takes_Over_Once_The_First_Lease_Is_Released()
    {
        var first = SingleInstanceLease.TryAcquire(MutexName, _directory, waitForExit: false);
        Assert.NotNull(first);

        var waiter = Task.Run(() => SingleInstanceLease.TryAcquire(MutexName, _directory, waitForExit: true));
        Thread.Sleep(300);
        first!.Dispose();

        using var taken = waiter.GetAwaiter().GetResult();
        Assert.NotNull(taken);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (IOException) { }
    }
}
