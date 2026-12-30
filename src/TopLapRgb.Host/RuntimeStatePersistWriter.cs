using System.Threading.Channels;
using TopLapRgb.Core;

namespace TopLapRgb.Host;

/// <summary>状态落盘后台队列：合并短时间内的连续变更，停止时在超时内排空。</summary>
internal sealed class RuntimeStatePersistWriter
{
    private const int ShutdownTimeoutMs = 2000;
    private readonly Channel<LightingStateDocument> _channel;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _task;
    private readonly Action<string> _report;

    public RuntimeStatePersistWriter(Func<LightingStateDocument, CancellationToken, Task> persist, Action<string> report)
    {
        _report = report;
        _channel = Channel.CreateUnbounded<LightingStateDocument>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false,
            AllowSynchronousContinuations = false,
        });
        _task = Task.Run(() => LoopAsync(persist, _channel.Reader, _cts.Token));
    }

    public void Enqueue(LightingStateDocument state) => _channel.Writer.TryWrite(state);

    private async Task LoopAsync(
        Func<LightingStateDocument, CancellationToken, Task> persist,
        ChannelReader<LightingStateDocument> reader,
        CancellationToken token)
    {
        try
        {
            while (await reader.WaitToReadAsync(token).ConfigureAwait(false))
            {
                if (!reader.TryRead(out var state)) continue;
                while (reader.TryRead(out var newer)) state = newer;
                try
                {
                    await persist(state, token).ConfigureAwait(false);
                    _report("状态已落盘");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _report("状态落盘失败：" + ex.GetType().Name + " " + ex.Message);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _report("状态落盘任务异常：" + ex.GetType().Name + " " + ex.Message);
        }
    }

    public async Task DrainAsync()
    {
        _channel.Writer.TryComplete();
        try
        {
            await _task.WaitAsync(TimeSpan.FromMilliseconds(ShutdownTimeoutMs)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _cts.Cancel();
            _report("状态落盘关闭超时，已取消等待");
            return;
        }
        catch (Exception ex)
        {
            _report("状态落盘任务异常：" + ex.GetType().Name + " " + ex.Message);
        }
        if (_task.IsCompleted) _cts.Dispose();
    }
}
