namespace Meitou.MobilePack;

/// <summary>
/// A counting gate the bake takes memory permits through. <c>SemaphoreSlim</c> cannot wait for several permits at once (its int argument
/// is a timeout, not a count), and taking them one at a time deadlocks on hold-and-wait, so a whole request either goes through at once or
/// waits without holding anything.
/// </summary>
sealed class MemoryGate
{
    /// <summary>
    /// Permits currently free.
    /// </summary>
    int _free;

    /// <summary>
    /// A gate of <paramref name="capacity"/> permits, all free.
    /// </summary>
    public MemoryGate(int capacity) => _free = capacity;

    /// <summary>
    /// Takes <paramref name="wanted"/> permits, waiting until all are free at once (at most the capacity may be asked for).
    /// </summary>
    public void Acquire(int wanted)
    {
        lock (this)
        {
            while (_free < wanted) Monitor.Wait(this);
            _free -= wanted;
        }
    }

    /// <summary>
    /// Returns <paramref name="count"/> permits and wakes whoever waits.
    /// </summary>
    public void Release(int count)
    {
        lock (this)
        {
            _free += count;
            Monitor.PulseAll(this);
        }
    }
}
