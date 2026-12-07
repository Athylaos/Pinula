namespace Pinula.API.Interface;

public interface IGroupLock
{
    Task AcquireAsync(Guid groupId, CancellationToken ct = default);
}
