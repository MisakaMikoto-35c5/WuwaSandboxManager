using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Text;

namespace Wsm.Connection.RemoteApp.Internal;

/// <summary>
/// Default <see cref="IRemoteAppShortcutWriter"/>. Writes a <c>.lnk</c> through
/// the shell link COM object (<c>CLSID_ShellLink</c>), pointing at the companion
/// <c>wsm</c> CLI so the connection is resolved live:
/// <c>connect &lt;id&gt; --remoteapp --program "&lt;program&gt;"
/// [--program-args "&lt;args&gt;"] --quiet</c>.
/// </summary>
/// <remarks>
/// The interfaces use .NET's source-generated COM interop
/// (<see cref="GeneratedComInterfaceAttribute"/>) instead of <c>[ComImport]</c>.
/// Built-in COM interop generates IL stubs at run time and is not supported by
/// Native AOT, which both the AOT CLI and the AOT WinUI manager need here.
/// </remarks>
internal sealed partial class ShellLinkShortcutWriter : IRemoteAppShortcutWriter
{
    private const uint ClsCtxInprocServer = 1;
    private static readonly Guid ShellLinkClsid = new("00021401-0000-0000-C000-000000000046");

    public unsafe void Create(RemoteAppShortcutRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.LinkPath))
        {
            throw new ArgumentException("A shortcut path is required.", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.CliExecutablePath))
        {
            throw new ArgumentException("A CLI executable path is required.", nameof(request));
        }

        var directory = Path.GetDirectoryName(request.LinkPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var clsid = ShellLinkClsid;
        var iid = typeof(IShellLinkW).GUID;
        var hr = CoCreateInstance(in clsid, IntPtr.Zero, ClsCtxInprocServer, in iid, out var linkPointer);
        if (hr < 0)
        {
            throw new InvalidOperationException(
                $"The shell link COM class could not be created (HRESULT 0x{hr:X8}).");
        }

        var link = ComInterfaceMarshaller<IShellLinkW>.ConvertToManaged((void*)linkPointer)
            ?? throw new InvalidOperationException("The shell link COM class returned no interface.");

        link.SetPath(request.CliExecutablePath);
        link.SetArguments(BuildArguments(request));
        link.SetWorkingDirectory(Path.GetDirectoryName(request.CliExecutablePath) ?? string.Empty);
        link.SetDescription(request.Description ?? request.Program);
        link.SetShowCmd(1); // SW_SHOWNORMAL
        link.SetIconLocation(request.IconPath ?? MstscClientTracker.ClientExecutablePath(), 0);

        var persistFileId = typeof(IPersistFile).GUID;
        hr = Marshal.QueryInterface(linkPointer, in persistFileId, out var persistPointer);
        if (hr < 0)
        {
            throw new InvalidOperationException(
                $"The shell link COM class does not expose IPersistFile (HRESULT 0x{hr:X8}).");
        }

        var persistFile = ComInterfaceMarshaller<IPersistFile>.ConvertToManaged((void*)persistPointer)
            ?? throw new InvalidOperationException("The shell link COM class returned no IPersistFile.");
        persistFile.Save(request.LinkPath, fRemember: 1);
    }

    /// <summary>The <c>wsm connect</c> command line the shortcut runs.</summary>
    internal static string BuildArguments(RemoteAppShortcutRequest request)
    {
        var arguments = new StringBuilder();
        arguments.Append("connect ").Append(request.SandboxId.ToString("D"));
        arguments.Append(" --remoteapp");
        arguments.Append(" --program \"").Append(request.Program).Append('"');

        if (!string.IsNullOrWhiteSpace(request.ProgramArguments))
        {
            arguments.Append(" --program-args \"").Append(request.ProgramArguments).Append('"');
        }

        // The console window is hidden and failures surface in a message box;
        // the shortcut must not leave a console window behind the application.
        arguments.Append(" --quiet");
        return arguments.ToString();
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoCreateInstance(
        in Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        in Guid riid,
        out IntPtr ppv);

    /// <summary>
    /// <c>IShellLinkW</c> (<c>000214F9-…</c>). Only the setters are called; the
    /// earlier slots are declared with pointer-shaped signatures to keep the
    /// vtable order correct without needing their marshalling support.
    /// </summary>
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    internal partial interface IShellLinkW
    {
        void GetPath(IntPtr pszFile, int cch, IntPtr pfd, uint fFlags);

        void GetIDList(out IntPtr ppidl);

        void SetIDList(IntPtr pidl);

        void GetDescription(IntPtr pszName, int cch);

        void SetDescription(string pszName);

        void GetWorkingDirectory(IntPtr pszDir, int cch);

        void SetWorkingDirectory(string pszDir);

        void GetArguments(IntPtr pszArgs, int cch);

        void SetArguments(string pszArgs);

        void GetHotkey(out short pwHotkey);

        void SetHotkey(short wHotkey);

        void GetShowCmd(out int piShowCmd);

        void SetShowCmd(int iShowCmd);

        void GetIconLocation(IntPtr pszIconPath, int cch, out int piIcon);

        void SetIconLocation(string pszIconPath, int iIcon);

        void SetRelativePath(string pszPathRel, uint dwReserved);

        void Resolve(IntPtr hwnd, uint fFlags);

        void SetPath(string pszFile);
    }

    /// <summary><c>IPersistFile</c> (<c>0000010b-…</c>— only <c>Save</c> is called.</summary>
    [GeneratedComInterface(StringMarshalling = StringMarshalling.Utf16)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    internal partial interface IPersistFile
    {
        void GetClassID(out Guid pClassID);

        [PreserveSig]
        int IsDirty();

        void Load(string pszFileName, uint dwMode);

        void Save(string? pszFileName, int fRemember);

        void SaveCompleted(string pszFileName);

        void GetCurFile(IntPtr ppszFileName);
    }
}
