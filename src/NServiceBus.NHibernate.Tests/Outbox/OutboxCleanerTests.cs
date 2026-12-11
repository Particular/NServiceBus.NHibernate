namespace NServiceBus.NHibernate.Tests.Outbox;

using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using Extensibility;
using NServiceBus.Features;
using NServiceBus.Outbox;
using NUnit.Framework;

// Validation for https://github.com/Particular/NServiceBus.NHibernate/issues/1513
// A cleanup failure arms the circuit breaker; a later successful cleanup must disarm it so no critical error is raised.
[TestFixture]
public class OutboxCleanerTests
{
    static readonly TimeSpan CleanupPeriod = TimeSpan.FromMilliseconds(50);
    static readonly TimeSpan CriticalErrorTriggerTime = TimeSpan.FromMilliseconds(500);

    [Test]
    public async Task Should_not_raise_critical_error_when_cleanup_recovers_before_trigger_time()
    {
        // First cleanup fails, every later cleanup succeeds
        var storage = new FakeOutboxStorage(attempt => attempt == 1);
        var criticalError = new RecordingCriticalError();
        var cleaner = new TestableOutboxCleaner(storage, criticalError);

        await cleaner.Start();
        await storage.WaitForSuccessAfterFailure.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Wait well past the point where the timer armed by the first failure would fire
        await Task.Delay(CriticalErrorTriggerTime * 3);
        await cleaner.Stop();

        Assert.Multiple(() =>
        {
            Assert.That(storage.SuccessfulAttempts, Is.GreaterThan(1), "Cleanup should have recovered and kept succeeding.");
            Assert.That(criticalError.Raised, Is.Empty,
                $"No critical error expected after recovery, but got: {string.Join(" | ", criticalError.Raised)}");
        });
    }

    [Test]
    public async Task Should_raise_critical_error_when_cleanup_keeps_failing()
    {
        var storage = new FakeOutboxStorage(_ => true);
        var criticalError = new RecordingCriticalError();
        var cleaner = new TestableOutboxCleaner(storage, criticalError);

        await cleaner.Start();
        await criticalError.FirstRaise.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cleaner.Stop();

        Assert.That(criticalError.Raised, Has.Some.Contains("Failed to clean the Outbox."));
    }

    [Test]
    public async Task Should_raise_critical_error_when_cleanup_fails_again_after_recovery()
    {
        // Fail once, recover, then fail permanently: breaker must re-arm and trigger
        var storage = new FakeOutboxStorage(attempt => attempt is 1 or >= 5);
        var criticalError = new RecordingCriticalError();
        var cleaner = new TestableOutboxCleaner(storage, criticalError);

        await cleaner.Start();
        await criticalError.FirstRaise.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await cleaner.Stop();

        Assert.That(criticalError.Raised, Has.Some.Contains("Failed to clean the Outbox."));
    }

    class TestableOutboxCleaner(INHibernateOutboxStorage storage, CriticalError criticalError)
        : OutboxCleaner(storage, criticalError, TimeSpan.FromDays(7), CleanupPeriod, CriticalErrorTriggerTime)
    {
        public Task Start() => OnStart(null);
        public Task Stop() => OnStop(null);
    }

    class RecordingCriticalError() : CriticalError((_, _) => Task.CompletedTask)
    {
        public ConcurrentQueue<string> Raised { get; } = new();
        public TaskCompletionSource FirstRaise { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override void Raise(string errorMessage, Exception exception, CancellationToken cancellationToken = default)
        {
            Raised.Enqueue($"{errorMessage} ({exception?.Message})");
            FirstRaise.TrySetResult();
        }
    }

    class FakeOutboxStorage(Func<int, bool> shouldFail) : INHibernateOutboxStorage
    {
        int attempts;
        int successfulAttempts;
        bool hasFailed;

        public int SuccessfulAttempts => Volatile.Read(ref successfulAttempts);
        public TaskCompletionSource WaitForSuccessAfterFailure { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task RemoveEntriesOlderThan(DateTime dateTime, CancellationToken cancellationToken = default)
        {
            var attempt = Interlocked.Increment(ref attempts);
            if (shouldFail(attempt))
            {
                hasFailed = true;
                throw new InvalidOperationException($"Simulated cleanup failure on attempt {attempt}");
            }

            Interlocked.Increment(ref successfulAttempts);
            if (hasFailed)
            {
                WaitForSuccessAfterFailure.TrySetResult();
            }
            return Task.CompletedTask;
        }

        public Task<OutboxMessage> Get(string messageId, ContextBag context, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task Store(OutboxMessage message, IOutboxTransaction transaction, ContextBag context, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task SetAsDispatched(string messageId, ContextBag context, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<IOutboxTransaction> BeginTransaction(ContextBag context, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
