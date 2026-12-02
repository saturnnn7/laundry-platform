namespace Laundry.Telemetry.Application.Messages;

public enum DeviceKind
{
    Washer,
    Dryer,
}

public enum MachinePhase
{
    Idle,
    Running,
    Finished,
    Fault,
}

public enum MachineStep
{
    Fill,
    Wash,
    Rinse,
    Spin,
    Heat,
    Dry,
    Cool,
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
