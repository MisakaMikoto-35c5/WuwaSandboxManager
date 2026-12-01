using System.Diagnostics;

namespace Wsm.Connection.Session.Internal;

/// <summary>
/// Default <see cref="ISessionProcessLauncher"/>. Starts the client through the
/// shell so AppExecutionAlias reparse points resolve with the correct package
/// identity.
/// </summary>
internal sealed class ShellSessionProcessLauncher : ISessionProcessLauncher
{
    public void Launch(ProcessStartInfo startInfo) => Process.Start(startInfo);
}
