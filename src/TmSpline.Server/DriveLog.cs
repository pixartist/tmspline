namespace TmSpline.Server;

/// <summary>
/// The car's path on the latest run in the game, as the TMSpline Openplanet plugin reports it while driving
/// (POST /api/game/drive, a few times a second), for the editor's drive line (GET /api/game/drive). Kept in memory only:
/// the run being driven, or the last one until the next starts.
/// </summary>
public sealed class DriveLog
{
    /// <summary>
    /// Numbers per sample: race time (ms since the run started), position (x, y, z), forward (x, y, z), up (x, y, z) and
    /// speed (km/h). Positions and directions in the game's world coordinates.
    /// </summary>
    public const int Stride = 11;
    /// <summary>Samples kept of one run (at 20 a second, over an hour and a half).</summary>
    private const int MaxSamples = 120_000;

    /// <summary>What the plugin sends.</summary>
    /// <param name="Session">Changes each time the plugin starts (its run numbers start again).</param>
    /// <param name="Run">The plugin's run number: a new one with each start, restart and reset.</param>
    /// <param name="Map">The map's UID (for the editor's information).</param>
    /// <param name="MapSize">The map's size in cells (x, y, z): the track's origin is the horizontal centre.</param>
    /// <param name="Samples">The new samples, <see cref="Stride"/> numbers each.</param>
    public sealed record Batch(string Session, int Run, string? Map, int[]? MapSize, float[]? Samples);

    /// <summary>What the editor gets: the run's samples from <c>From</c> on.</summary>
    /// <param name="Run">The server's number for the run (0: nothing driven yet).</param>
    /// <param name="Total">How many samples the run has in all.</param>
    public sealed record Snapshot(int Run, string Map, int[] MapSize, int From, int Total, float[] Samples, DateTimeOffset Updated);

    private readonly object _lock = new();
    private readonly List<float> _samples = new();
    private string _key = "";
    private int _run;
    private string _map = "";
    private int[] _mapSize = [48, 40, 48];
    private DateTimeOffset _updated = DateTimeOffset.MinValue;

    /// <summary>Adds a batch; a new session or run number starts a new run. False when the batch is malformed.</summary>
    public bool Add(Batch batch)
    {
        var samples = batch.Samples ?? [];
        if (samples.Length % Stride != 0 || string.IsNullOrEmpty(batch.Session)) return false;
        if (samples.Any(v => !float.IsFinite(v))) return false;
        lock (_lock)
        {
            var key = $"{batch.Session}/{batch.Run}";
            if (key != _key)
            {
                _key = key;
                _run++;
                _samples.Clear();
            }
            if (batch.Map is { Length: > 0 } map) _map = map;
            if (batch.MapSize is { Length: 3 } size && size.All(s => s > 0 && s <= 1000)) _mapSize = size;
            var room = MaxSamples * Stride - _samples.Count;
            _samples.AddRange(room >= samples.Length ? samples : samples.Take(Math.Max(0, room) / Stride * Stride));
            _updated = DateTimeOffset.UtcNow;
        }
        return true;
    }

    /// <summary>
    /// The latest run's samples from sample <paramref name="from"/> on, when <paramref name="run"/> is still the latest
    /// run; otherwise the latest run from its start. Null when nothing was driven yet.
    /// </summary>
    public Snapshot? Read(int run, int from)
    {
        lock (_lock)
        {
            if (_run == 0) return null;
            var total = _samples.Count / Stride;
            if (run != _run || from < 0 || from > total) from = 0;
            var part = _samples.GetRange(from * Stride, (total - from) * Stride).ToArray();
            return new Snapshot(_run, _map, _mapSize, from, total, part, _updated);
        }
    }
}
