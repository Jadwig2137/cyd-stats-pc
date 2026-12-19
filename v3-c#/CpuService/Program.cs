using System.Diagnostics;
using System.Security.Principal;
using System.ServiceProcess;

namespace CydStats;

static class Program
{
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "CYD Stats CPU");
    static readonly string Installed = Path.Combine(Folder, "CydStats.CpuService.exe");
    const string Name = TemperaturePipe.Service;

    static int Main(string[] args)
    {
        try
        {
            if (args is ["--service", var account])
            {
                ServiceBase.Run(new ReaderService(new SecurityIdentifier(account)));
                return 0;
            }
            if (args is ["--install"] or ["--remove"])
            {
                using var identity = WindowsIdentity.GetCurrent();
                var setup = new ProcessStartInfo(Environment.ProcessPath!)
                {
                    UseShellExecute = true, Verb = "runas", WorkingDirectory = Environment.SystemDirectory,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    ArgumentList = { "--setup", args[0], identity.User!.Value }
                };
                using var child = Process.Start(setup)!;
                child.WaitForExit();
                if (child.ExitCode != 0) Console.Error.WriteLine($"Setup failed ({child.ExitCode}). Check the service and Program Files folder.");
                return child.ExitCode;
            }
            if (args is ["--setup", var action, var sid] &&
                new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            {
                if (action == "--install") Install(new SecurityIdentifier(sid));
                else if (action == "--remove") Remove();
                else return 2;
                return 0;
            }
            Console.Error.WriteLine("Use --install or --remove from the published folder.");
            return 2;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }

    static void Control(params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "sc.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        process.WaitForExit();
        if (process.ExitCode != 0) throw new IOException($"Service control returned {process.ExitCode}.");
    }

    static void Install(SecurityIdentifier user)
    {
        if (Directory.Exists(Folder)) throw new IOException("Remove the old service first.");
        Directory.CreateDirectory(Folder);
        bool registered = false;
        try
        {
            File.Copy(Environment.ProcessPath!, Installed);
            Control("create", Name, "binPath=", $"\"{Installed}\" --service {user.Value}",
                "start=", "auto", "DisplayName=", "CYD Stats CPU Temperature");
            registered = true;
            Control("description", Name, "Reads CPU temperature for the CYD Stats desktop app while connected.");
            Control("start", Name);
            using var controller = new ServiceController(Name);
            controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
        }
        catch
        {
            if (registered) Remove();
            else { File.Delete(Installed); Directory.Delete(Folder); }
            throw;
        }
    }

    static void Remove()
    {
        if (!File.Exists(Installed) || File.GetAttributes(Folder).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("No matching service installation.");
        using (var controller = new ServiceController(Name))
        {
            if (controller.Status != ServiceControllerStatus.Stopped)
            {
                controller.Stop();
                controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(30));
            }
        }
        Control("delete", Name);
        File.Delete(Installed);
        Directory.Delete(Folder);
    }
}
