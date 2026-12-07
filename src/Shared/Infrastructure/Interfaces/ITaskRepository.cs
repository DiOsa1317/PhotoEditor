using Shared.Domain;

namespace Shared.Infrastructure.Interfaces;

public interface ITaskRepository
{
    Task<ImageTask> InsertAsync(ImageTask task, CancellationToken cancellationToken = default);
    Task<ImageTask> FindByIdAsync(string id, CancellationToken cancellationToken = default);
    Task UpdateAsync(ImageTask task, CancellationToken cancellationToken = default);
    Task DeleteAsync(string id, CancellationToken cancellationToken = default);
    Task<PageList<ImageTask>> GetPageAsync(int pageNumber, int pageSize, CancellationToken cancellationToken = default);
    Task<PageList<ImageTask>> GetPageByUserIdAsync(string userId, int pageNumber, int pageSize, CancellationToken cancellationToken = default);
    Task<List<ImageTask>> GetStuckTasksAsync(CancellationToken cancellationToken = default);
    Task<ImageTask?> TryAcquireLeaseAsync(string id, string owner, DateTime leaseUntil, CancellationToken cancellationToken = default);
    Task<ImageTask?> TryReclaimStuckTaskAsync(string id, CancellationToken cancellationToken = default);
}