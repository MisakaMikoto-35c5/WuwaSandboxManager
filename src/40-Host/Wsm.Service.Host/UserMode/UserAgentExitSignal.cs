namespace Wsm.Service.Host.UserMode;

/// <summary>
/// Global named event the service sets on stop so per-session trays can exit.
/// The service also tracks the tray PIDs it launched and terminates them as a
/// fallback, so a tray that cannot open the event (default DACL) still stops.
/// </summary>
internal static class UserAgentExitSignal
{
    public const string Name = @"Global\Wsm.UserAgent.Exit";

    /// <summary>Creates/reset the event; only the service calls this.</summary>
    public static EventWaitHandle CreateForService()
        => new(
            initialState: false,
            mode: EventResetMode.ManualReset,
            name: Name,
            createdNew: out _);

    /// <summary>Opens the service event when it exists (tray/proxy mode).</summary>
    public static EventWaitHandle? TryOpen()
    {
        try
        {
            return EventWaitHandle.OpenExisting(Name);
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }
}
