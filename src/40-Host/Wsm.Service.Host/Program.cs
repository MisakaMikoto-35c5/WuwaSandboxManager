using System.ServiceProcess;
using Wsm.Service.Host;
using Wsm.Service.Host.Internal;
using Wsm.Service.Host.UserMode;

// WSM agent / tray entry point. One binary, three roles:
//
//   Wsm.Service.Host.exe --console          foreground owner (development / verification)
//   Wsm.Service.Host.exe --user             per-session tray/proxy; owner when no service
//   Wsm.Service.Host.exe --user --proxy-only
//                                           proxy-only tray (never loads an engine)
//   Wsm.Service.Host.exe --data <folder>    config & data folder override
//   Wsm.Service.Host.exe                    Windows Service Control Manager (SCM)
//
// The SCM launch has no arguments. An interactive launch with no arguments is
// treated as --user so the same binary can be started by an administrator when
// no service is installed.
var dataFolder = WsmServiceHost.ParseDataFolder(args);

switch (AgentModeSelector.Select(args, Environment.UserInteractive))
{
    case AgentMode.Console:
        await WsmServiceHost.RunConsoleAsync(args, dataFolder);
        break;

    case AgentMode.User:
        Environment.ExitCode = await UserAgentHost.RunAsync(args, dataFolder);
        break;

    default:
        ServiceBase.Run(new WsmWindowsService(args, dataFolder));
        break;
}
