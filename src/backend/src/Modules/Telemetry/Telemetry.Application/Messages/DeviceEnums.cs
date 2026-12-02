namespace Laundry.Telemetry.Application.Messages;

public enum DeviceKind
{
    Washer,
    Dryer,
}

public enum DeviceState
{
    Online,
    Offline,
}

public enum DeviceEventType
{
    ButtonPressed,
}
