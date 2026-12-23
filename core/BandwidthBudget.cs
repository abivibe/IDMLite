namespace IDMLite.Core;

/// <summary>Estimate shared throughput from traffic already requested by the user.</summary>
public sealed class BandwidthBudget
{
    private long _limit, _baseline;
    private double _start, _nextProbe;
    private bool _sampling;

    public long Sample(long transferred, double seconds, bool active)
    {
        if (!active)
        {
            _sampling = false;
            _limit = 0;
            _baseline = transferred;
            return 0;
        }
        if (!_sampling)
        {
            if (_limit != 0 && seconds < _nextProbe) return _limit;
            if (transferred == _baseline) return _limit;
            // Release only the automatic cap during a probe. A manual cap stays in force.
            _sampling = true;
            _start = seconds;
            _baseline = transferred;
            return _limit = 0;
        }
        double elapsed = seconds - _start;
        if (elapsed < 4) return 0;
        long rate = (long)((transferred - _baseline) / elapsed);
        _sampling = false;
        _baseline = transferred;
        // A stalled source is not a useful estimate of the link capacity.
        if (rate < 128 * 1024) return 0;
        _nextProbe = seconds + 45;
        return _limit = rate * 9 / 10;
    }
}
