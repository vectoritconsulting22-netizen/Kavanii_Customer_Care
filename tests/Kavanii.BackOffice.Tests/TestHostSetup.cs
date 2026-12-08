using System.Runtime.CompilerServices;

namespace Kavanii.BackOffice.Tests;

/// <summary>
/// Runs once when the test assembly loads. Every test class starts its own in-process Back Office, and SQLite does its
/// work synchronously, so a full run blocks many thread-pool threads at once. The pool only adds about one thread a second
/// past its minimum, which left requests queued for minutes and HttpClient giving up after 100 seconds. A higher minimum
/// lets the pool keep up.
/// </summary>
internal static class TestHostSetup
{
    [ModuleInitializer]
    internal static void RaiseThreadPoolFloor()
    {
        ThreadPool.GetMinThreads(out var workers, out var io);
        ThreadPool.SetMinThreads(Math.Max(workers, 256), Math.Max(io, 256));
    }
}
