namespace Meitou.MobilePack;

/// <summary>
/// What the walk and the bake saw: per-category counts and bytes, skipped files with reasons, failures, and the format conversions the
/// report lists. Locked, since the bake fills it from many threads.
/// </summary>
sealed class Stats
{
    /// <summary>
    /// One report row: files, source bytes, and the bytes in the pack (an estimate during --dry-run, exact after a bake).
    /// </summary>
    public sealed class Category
    {
        /// <summary>
        /// Files in this category.
        /// </summary>
        public int Count;

        /// <summary>
        /// Their size in the install.
        /// </summary>
        public long SourceBytes;

        /// <summary>
        /// Their baked size (dry-run: the projected size of the format and chain, marked as an estimate by the report).
        /// </summary>
        public long OutputBytes;
    }

    /// <summary>
    /// One skipped file, with the reason it stays in the base install.
    /// </summary>
    public sealed record Skip(string Relative, string Reason);

    /// <summary>
    /// One file the bake tried and could not write.
    /// </summary>
    public sealed record Failure(string Relative, string Error);

    /// <summary>
    /// The lock guarding everything below.
    /// </summary>
    readonly object _gate = new();

    /// <summary>
    /// The rows by category label.
    /// </summary>
    readonly Dictionary<string, Category> _categories = new(StringComparer.Ordinal);

    /// <summary>
    /// The format conversions applied (label, files).
    /// </summary>
    readonly Dictionary<string, int> _conversions = new(StringComparer.Ordinal);

    /// <summary>
    /// Every skipped file.
    /// </summary>
    readonly List<Skip> _skips = [];

    /// <summary>
    /// Every failed file.
    /// </summary>
    readonly List<Failure> _failures = [];

    /// <summary>
    /// Files the bake wrote into the pack.
    /// </summary>
    public int BakedCount { get; private set; }

    /// <summary>
    /// Bytes the bake wrote into the pack (dry-run: never called; the projection uses the estimates).
    /// </summary>
    public long BakedBytes { get; private set; }

    /// <summary>
    /// Records a file whose plan was decided (before any baking).
    /// </summary>
    public void Planned(Job job, long outputEstimate = 0)
    {
        lock (_gate)
        {
            var row = Row(job.Category);
            row.Count++;
            row.SourceBytes += job.SourceBytes;
            row.OutputBytes += outputEstimate;
            if (job.Action == JobAction.Skip) _skips.Add(new Skip(job.Relative, job.Reason ?? "?"));
        }
    }

    /// <summary>
    /// Records a file as baked with its real size and conversion.
    /// </summary>
    public void Baked(Job job, long outputBytes, string conversion)
    {
        lock (_gate)
        {
            BakedCount++;
            BakedBytes += outputBytes;
            job.PackBytes = outputBytes;
            Row(job.Category).OutputBytes += outputBytes;

            // Only real conversions label the map; a straight BC1/BC3/BC4/BC5 re-encode of its own family is the common case, not a note.
            if (conversion.Length > 3) _conversions[conversion] = _conversions.GetValueOrDefault(conversion) + 1;
        }
    }

    /// <summary>
    /// Records a failed file.
    /// </summary>
    public void Failed(string relative, string error)
    {
        lock (_gate) _failures.Add(new Failure(relative, error));
    }

    /// <summary>
    /// A snapshot of the categories, by label.
    /// </summary>
    public (string Label, Category Row)[] Categories()
    {
        lock (_gate) return _categories.Select(p => (p.Key, p.Value)).OrderBy(p => p.Key, StringComparer.Ordinal).ToArray();
    }

    /// <summary>
    /// A snapshot of the format conversions, by label.
    /// </summary>
    public (string Label, int Count)[] Conversions()
    {
        lock (_gate) return _conversions.Select(p => (p.Key, p.Value)).OrderByDescending(p => p.Value).ToArray();
    }

    /// <summary>
    /// A snapshot of the skipped files.
    /// </summary>
    public Skip[] Skips()
    {
        lock (_gate) return _skips.ToArray();
    }

    /// <summary>
    /// A snapshot of the failed files.
    /// </summary>
    public Failure[] Failures()
    {
        lock (_gate) return _failures.ToArray();
    }

    /// <summary>
    /// The row of <paramref name="label"/>, made when new; only called under <see cref="_gate"/>.
    /// </summary>
    Category Row(string label) => _categories.TryGetValue(label, out var row) ? row : _categories[label] = new Category();
}
