using FastEndpoints;
using Xunit;

namespace JobQueue;

public partial class JobQueueTests
{
    [Fact]
    public void default_dequeue_after_ignores_leases()
    {
        IJobStorageRecord record = new BasicJob();

        record.DequeueAfter.ShouldBe(default);
        record.DequeueAfter = DateTime.UtcNow.AddHours(1);
        record.DequeueAfter.ShouldBe(default);
    }
}
