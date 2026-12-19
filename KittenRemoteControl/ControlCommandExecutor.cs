namespace KittenRemoteControl;

internal static class ControlCommandExecutor
{
    internal static T Execute<T>(object? expectedVehicle, Func<object?> getCurrentVehicle, Func<T> action,
        CancellationToken cancellationToken = default)
    {
        if (expectedVehicle == null)
            throw new InvalidOperationException("No vehicle controlled");

        return MainThreadDispatcher.Invoke(() =>
        {
            if (!ReferenceEquals(getCurrentVehicle(), expectedVehicle))
                throw new InvalidOperationException("Controlled vehicle changed before the command could run");
            return action();
        }, cancellationToken);
    }

    internal static void Execute(object? expectedVehicle, Func<object?> getCurrentVehicle, Action action,
        CancellationToken cancellationToken = default)
        => Execute(expectedVehicle, getCurrentVehicle, () => { action(); return true; }, cancellationToken);
}