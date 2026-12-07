using System.Data;

using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Interface;

namespace Pinula.API.Extensions;

public static class GroupLockExtensions
{
    public static async Task<T> ExecuteLockedAsync<T>(this PinulaDbContext db, IGroupLock groupLock, Guid groupId, Func<Task<T>> action, CancellationToken ct = default)
    {
        // Read committed: queries after the wait see what the previous lock holder committed.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await groupLock.AcquireAsync(groupId, ct);

        var result = await action();

        await transaction.CommitAsync(ct);
        return result;
    }
}
