namespace LowCodePlatform.Workflow.IntegrationTests.Support;

/// <summary>
/// Controllable <see cref="TimeProvider"/> for deterministic workflow timer tests. Only
/// <see cref="GetUtcNow"/> is overridden; timers are not used by the workflow runtime.
/// </summary>
public sealed class MutableTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow;

    public MutableTimeProvider(DateTimeOffset start)
    {
        _utcNow = start;
    }

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);

    public void SetUtcNow(DateTimeOffset value) => _utcNow = value;
}
