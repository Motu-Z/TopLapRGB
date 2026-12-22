namespace TopLapRgb.Core;

/// <summary>设备写入或回滚结果不确定时抛出：调用方不得盲目重试，需等待对账。</summary>
public sealed class CommandOutcomeUnknownException(string message, Exception? inner = null)
    : Exception(message, inner);

/// <summary>输入监听状态：设备数为 0 或监听线程失效时，宿主必须停止空闲熄灯并立即唤醒。</summary>
public interface IInputDeviceStatus
{
    int InputDeviceCount { get; }
    bool IsListenerAlive { get; }
}

/// <summary>可选设备空闲熄灯能力：驱动内部完成熄灯与恢复，宿主不感知协议。</summary>
public interface IDeviceIdleControl
{
    bool IsIdleSleeping { get; }
    bool TryEnterIdleSleep();
    bool ExitIdleSleep();
}

public enum DeviceMaintenanceResult : byte
{
    Ok = 0,
    BrightnessChanged = 1,
    ExternalControlDetected = 2,
    Disconnected = 3,
    OutcomeUnknown = 4,
}

/// <summary>可选设备维护钩子：回读、对账与时间窗由驱动内部管理，宿主只处理通用结果。</summary>
public interface IDeviceMaintenance
{
    DeviceMaintenanceResult Maintain(out int brightnessPercent);
    void NotifyPowerSourceChanged();
}
