namespace AudioYotoShelf.Infrastructure.Services;

/// <summary>
/// Runs the handler on the reporting thread. <see cref="Progress{T}"/> posts to the thread pool, where two
/// reports can run out of order, and a percent that goes backwards in the step text is worse than none.
/// </summary>
public sealed class InlineProgress<T>(Action<T> handler) : IProgress<T>
{
    public void Report(T value) => handler(value);
}
