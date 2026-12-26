using System;

namespace Pinula.Admin.Services;

public sealed class SessionState
{
    public event Action? Expired;

    public void NotifyExpired() => Expired?.Invoke();
}
