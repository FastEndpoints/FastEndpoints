using Xunit;

namespace JobQueue;

public partial class JobQueueTests
{
    [Fact]
    public async Task distributed_executor_selects_only_due_unleased_jobs_in_its_queue()
    {
        using var appStopping = new CancellationTokenSource();
        var storage = new DistributedRefillStorage();
        var queue = CreateDistributedRefillQueue(storage, appStopping);
        var lease = TimeSpan.FromMinutes(2);
        queue.SetLimits(3, lease, TimeSpan.FromSeconds(5));

        try
        {
            var search = await storage.FirstSearch.Task.WaitAsync(TimeSpan.FromSeconds(5));
            search.Limit.ShouldBe(3);
            search.ExecutionTimeLimit.ShouldBe(lease);
            var matches = search.Match.Compile();
            var past = DateTime.UtcNow.AddHours(-1);
            var future = DateTime.UtcNow.AddHours(1);
            DistributedRefillRecord Job() => new() { QueueID = search.QueueID, ExecuteAfter = past, ExpireOn = future };

            var leased = Job();
            matches(leased).ShouldBeTrue();
            leased.DequeueAfter = future;
            matches(leased).ShouldBeFalse();
            leased.DequeueAfter = past;
            matches(leased).ShouldBeTrue();

            var otherQueue = Job();
            otherQueue.QueueID = "other";
            matches(otherQueue).ShouldBeFalse();

            var completed = Job();
            completed.IsComplete = true;
            matches(completed).ShouldBeFalse();

            var scheduled = Job();
            scheduled.ExecuteAfter = future;
            matches(scheduled).ShouldBeFalse();

            var expired = Job();
            expired.ExpireOn = past;
            matches(expired).ShouldBeFalse();
        }
        finally
        {
            appStopping.Cancel();
            await queue.ExecutorTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }
}