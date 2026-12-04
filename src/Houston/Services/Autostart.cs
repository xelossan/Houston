using System.IO;
using System.Security;
using System.Security.Principal;
using System.Xml.Linq;

namespace Houston.Services;

/// <summary>
/// The scheduled task that starts Houston with administrator rights without asking: at logon when
/// "Start with Windows" is on, and on demand whenever Houston is opened (see <see cref="Elevation"/>).
/// </summary>
internal static class Autostart {
    public const string TaskName = "Houston";
    private const string TrayArgument = "--tray";
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    // ITaskFolder.RegisterTask flags and logon type
    private const int TaskCreateOrUpdate = 6;
    private const int TaskLogonInteractiveToken = 3;

    /// <summary>The executable the task starts, or null when there is no task (or it cannot be read).</summary>
    public static string? TaskCommand() => (string?) TaskXml()?.Descendants(Ns + "Command").FirstOrDefault();

    public static bool StartsAtLogon() =>
        TaskXml()?.Descendants(Ns + "LogonTrigger").Any(t => (string?) t.Element(Ns + "Enabled") != "false") == true;

    public static bool RunTask()
    {
        try {
            Folder().GetTask(TaskName).Run(null);
            return true;
        }
        catch (Exception e) {
            Log.Write("Running Houston's scheduled task failed", e);
            return false;
        }
    }

    /// <summary>Creates or updates the task, for this copy of Houston. Needs administrator rights.</summary>
    public static void Register(bool atLogon)
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown executable path.");
        string user;
        using (var identity = WindowsIdentity.GetCurrent()) user = identity.Name;

        var trigger = atLogon
            ? $"""
               <LogonTrigger>
                 <Enabled>true</Enabled>
                 <UserId>{SecurityElement.Escape(user)}</UserId>
               </LogonTrigger>
               """
            : "";

        // the defaults would stop Houston on battery power or after three days, and run it at a low priority
        var xml = $"""
                   <?xml version="1.0" encoding="UTF-16"?>
                   <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
                     <RegistrationInfo>
                       <Description>Starts Houston, which runs additional Apollo instances, with administrator rights.</Description>
                     </RegistrationInfo>
                     <Triggers>{trigger}</Triggers>
                     <Principals>
                       <Principal id="Author">
                         <UserId>{SecurityElement.Escape(user)}</UserId>
                         <LogonType>InteractiveToken</LogonType>
                         <RunLevel>HighestAvailable</RunLevel>
                       </Principal>
                     </Principals>
                     <Settings>
                       <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                       <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                       <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                       <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                       <AllowHardTerminate>true</AllowHardTerminate>
                       <StartWhenAvailable>false</StartWhenAvailable>
                       <Priority>4</Priority>
                       <Enabled>true</Enabled>
                     </Settings>
                     <Actions Context="Author">
                       <Exec>
                         <Command>{SecurityElement.Escape(exe)}</Command>
                         <Arguments>{TrayArgument}</Arguments>
                       </Exec>
                     </Actions>
                   </Task>
                   """;

        Folder().RegisterTask(TaskName, xml, TaskCreateOrUpdate, null, null, TaskLogonInteractiveToken, null);
    }

    /// <summary>Keeps the task pointing at this copy of Houston, after it was moved or installed elsewhere.</summary>
    public static void PointHere()
    {
        var command = TaskCommand();
        if (command == null || IsThisExe(command)) return;

        Register(StartsAtLogon());
    }

    public static bool IsThisExe(string path)
    {
        var exe = Environment.ProcessPath;
        try {
            return exe != null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) {
            return false;
        }
    }

    private static XDocument? TaskXml()
    {
        try {
            return XDocument.Parse((string) Folder().GetTask(TaskName).Xml);
        }
        catch (Exception) {
            // no such task, or not readable from here
            return null;
        }
    }

    private static dynamic Folder()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service") ?? throw new InvalidOperationException("The Task Scheduler is not available.");
        dynamic service = Activator.CreateInstance(type)!;
        service.Connect();
        return service.GetFolder(@"\");
    }
}
