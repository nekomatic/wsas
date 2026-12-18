using WSAS.Common.Primitives;

namespace WSAS.Core.Services.Experiments;

internal sealed class ExperimentalStationStore
{
    private readonly int _maxUniqueStations;
    private readonly Dictionary<string, int> _indexByName;
    private readonly Dictionary<string, int>.AlternateLookup<ReadOnlySpan<char>> _lookup;

    private string[] _names;
    private StationMeasurementState[] _states;
    private int _count;

    public ExperimentalStationStore(
        int maxUniqueStations = PipelineConstants.DefaultMaxUniqueStations,
        int initialCapacity = PipelineConstants.DefaultInitialStationCapacity)
    {
        _maxUniqueStations = maxUniqueStations > 0
            ? maxUniqueStations
            : PipelineConstants.DefaultMaxUniqueStations;

        int capacity = Math.Min(
            Math.Max(initialCapacity, PipelineConstants.MinInitialStationCapacity),
            _maxUniqueStations);
        _indexByName = new Dictionary<string, int>(capacity, StringComparer.OrdinalIgnoreCase);
        _lookup = _indexByName.GetAlternateLookup<ReadOnlySpan<char>>();
        _names = new string[capacity];
        _states = new StationMeasurementState[capacity];
    }

    public int Count => _count;

    public Result<PipelineError, int> LocateOrCreateSlot(
        ReadOnlySpan<char> normalizedStationName,
        short initialTemperatureTenths,
        long lineNumber,
        out bool created)
    {
        if (normalizedStationName.IsEmpty)
        {
            created = false;
            return PipelineResult.InvalidStationName<int>("Normalized station name cannot be empty.", lineNumber);
        }

        if (_lookup.TryGetValue(normalizedStationName, out int existingSlot))
        {
            created = false;
            return PipelineResult.Ok(existingSlot);
        }

        if (_count >= _maxUniqueStations)
        {
            created = false;
            return PipelineResult.StationLimitExceeded<int>(
                $"Unique station count exceeds configured limit of {_maxUniqueStations}.",
                lineNumber);
        }

        if (_count == _names.Length)
        {
            GrowStorage();
        }

        string key = new string(normalizedStationName);
        int slot = _count++;
        _names[slot] = key;
        _states[slot] = StationMeasurementState.Create(initialTemperatureTenths);
        _indexByName.Add(key, slot);

        created = true;
        return PipelineResult.Ok(slot);
    }

    public void ApplyReading(int slotIndex, short temperatureTenths)
    {
        _states[slotIndex].Apply(temperatureTenths);
    }

    public Result<PipelineError, Unit> RecordReading(
        ReadOnlySpan<char> normalizedStationName,
        short temperatureTenths,
        long lineNumber)
    {
        Result<PipelineError, int> locateResult = LocateOrCreateSlot(
            normalizedStationName,
            temperatureTenths,
            lineNumber,
            out bool created);

        if (locateResult.TryGetError(out PipelineError error))
        {
            return error.ToErr<Unit>();
        }

        if (locateResult.TryGetValue(out int slot) && !created)
        {
            ApplyReading(slot, temperatureTenths);
        }

        return PipelineResult.Ok();
    }

    public StationSummary[] BuildSortedSummaries()
    {
        if (_count == 0)
        {
            return Array.Empty<StationSummary>();
        }

        var summaries = new StationSummary[_count];
        for (int i = 0; i < _count; i++)
        {
            summaries[i] = _states[i].ToSummary(_names[i]);
        }

        Array.Sort(summaries, static (left, right) => string.CompareOrdinal(left.StationName, right.StationName));
        return summaries;
    }

    private void GrowStorage()
    {
        int doubled = _names.Length <= (_maxUniqueStations / 2)
            ? _names.Length * 2
            : _maxUniqueStations;

        Array.Resize(ref _names, doubled);
        Array.Resize(ref _states, doubled);
    }
}
