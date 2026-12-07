using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Interface;

namespace Pinula.API.Services;

public class PostgresGroupLock : IGroupLock
{
    private readonly PinulaDbContext _db;

    public PostgresGroupLock(PinulaDbContext db)
    {
        _db = db;
    }

    public async Task AcquireAsync(Guid groupId, CancellationToken ct = default)
    {
        if (_db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("The group lock can only be acquired inside a transaction.");

        await _db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({groupId.ToString()}, 0))", ct);
    }
}
