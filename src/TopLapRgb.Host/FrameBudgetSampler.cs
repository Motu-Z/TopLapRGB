namespace TopLapRgb.Host;

/// <summary>帧耗时采样：6×5 分钟的直方图环形窗，覆盖最近 30 分钟，只读不参与调度。</summary>
internal sealed class FrameBudgetSampler
{
    private const int SlotSpanSeconds = 300;
    private const int SlotCount = 6;
    private const double BucketMs = 0.25;
    private const int BucketCount = 257;
    private const double ReportIntervalSeconds = 300;

    private readonly int[][] _buckets = new int[SlotCount][];
    private readonly long[] _slotIndex = new long[SlotCount];
    private readonly int[] _frames = new int[SlotCount];
    private readonly int[] _wsFrames = new int[SlotCount];
    private readonly double[] _sumMs = new double[SlotCount];
    private readonly double[] _maxMs = new double[SlotCount];
    private readonly double[] _sumRenderMs = new double[SlotCount];
    private readonly int[] _renderFrames = new int[SlotCount];
    private readonly long[] _sumAlloc = new long[SlotCount];
    private readonly int[] _allocFrames = new int[SlotCount];
    private double _nextReport = ReportIntervalSeconds;

    public FrameBudgetSampler()
    {
        for (int i = 0; i < SlotCount; i++)
        {
            _buckets[i] = new int[BucketCount];
            _slotIndex[i] = -1;
        }
    }

    public void Record(double nowSeconds, double elapsedMs, bool wsFrame, double renderMs = double.NaN, long allocatedBytes = -1)
    {
        if (elapsedMs < 0 || double.IsNaN(elapsedMs)) elapsedMs = 0;
        long slotId = (long)(nowSeconds / SlotSpanSeconds);
        int slot = (int)(slotId % SlotCount);
        if (_slotIndex[slot] != slotId)
        {
            _slotIndex[slot] = slotId;
            Array.Clear(_buckets[slot]);
            _frames[slot] = 0;
            _wsFrames[slot] = 0;
            _sumMs[slot] = 0;
            _maxMs[slot] = 0;
            _sumRenderMs[slot] = 0;
            _renderFrames[slot] = 0;
            _sumAlloc[slot] = 0;
            _allocFrames[slot] = 0;
        }
        int bucket = elapsedMs >= BucketCount * BucketMs ? BucketCount - 1 : (int)(elapsedMs / BucketMs);
        _buckets[slot][bucket]++;
        _frames[slot]++;
        if (wsFrame) _wsFrames[slot]++;
        _sumMs[slot] += elapsedMs;
        if (elapsedMs > _maxMs[slot]) _maxMs[slot] = elapsedMs;
        if (!double.IsNaN(renderMs))
        {
            _sumRenderMs[slot] += Math.Max(0.0, renderMs);
            _renderFrames[slot]++;
        }
        if (allocatedBytes >= 0)
        {
            _sumAlloc[slot] += allocatedBytes;
            _allocFrames[slot]++;
        }
    }

    public string? TakeReport(double nowSeconds, bool force)
    {
        if (!force && nowSeconds < _nextReport) return null;
        if (force) return BuildReport(nowSeconds);
        while (_nextReport <= nowSeconds) _nextReport += ReportIntervalSeconds;
        return BuildReport(nowSeconds);
    }

    private string? BuildReport(double nowSeconds)
    {
        long currentSlotId = (long)(nowSeconds / SlotSpanSeconds);
        long minSlotId = currentSlotId - (SlotCount - 1);
        int frames = 0, wsFrames = 0, renderFrames = 0, allocFrames = 0;
        double sumMs = 0, maxMs = 0, sumRenderMs = 0;
        long sumAlloc = 0;
        Span<int> histogram = stackalloc int[BucketCount];
        histogram.Clear();
        for (int slot = 0; slot < SlotCount; slot++)
        {
            long id = _slotIndex[slot];
            if (id < minSlotId || id > currentSlotId) continue;
            frames += _frames[slot];
            wsFrames += _wsFrames[slot];
            sumMs += _sumMs[slot];
            if (_maxMs[slot] > maxMs) maxMs = _maxMs[slot];
            renderFrames += _renderFrames[slot];
            sumRenderMs += _sumRenderMs[slot];
            allocFrames += _allocFrames[slot];
            sumAlloc += _sumAlloc[slot];
            var buckets = _buckets[slot];
            for (int b = 0; b < BucketCount; b++)
                if (buckets[b] != 0) histogram[b] += buckets[b];
        }
        if (frames == 0) return null;

        int rank = (int)Math.Ceiling(frames * 0.95);
        int cumulative = 0;
        double p95Ms = 0;
        bool overflow = false;
        for (int b = 0; b < BucketCount; b++)
        {
            cumulative += histogram[b];
            if (cumulative < rank) continue;
            if (b == BucketCount - 1) overflow = true;
            else p95Ms = b * BucketMs;
            break;
        }
        string p95Text = overflow ? ">=" + (BucketCount - 1) * BucketMs + "ms" : p95Ms.ToString("0.00") + "ms";
        double avgMs = sumMs / frames;
        string report = $"帧预算 p95={p95Text} 平均={avgMs:0.00}ms 最大={maxMs:0.00}ms 帧={frames} WS帧={wsFrames}";
        if (renderFrames > 0) report += $" 渲染均={sumRenderMs / renderFrames:0.00}ms";
        if (allocFrames > 0) report += $" 分配均={sumAlloc / allocFrames}B/帧";
        return report;
    }
}
