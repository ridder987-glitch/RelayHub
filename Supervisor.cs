using System.Diagnostics;
using System.Security.Principal;

internal static class Supervisor
{
    // Both processes hold the activation event. It also prevents duplicates if
    // the supervisor quits while its dashboard remains open.
    internal static int Run(string[] args)
    {
        bool external = args.Contains("--https") || BootHost.Present;
        int port = Hub.Port;
        string name = @"Local\RelayHub-" + WindowsIdentity.GetCurrent().User!.Value;
#if DEBUG
        bool probe = args.Contains("--recovery-check");
        if (probe) { name += "-check"; port = 41712; external = false; }
#endif
        int token = Array.IndexOf(args, "--dashboard");
        using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, name, out bool first);
        if (token >= 0)
        {
            if (first || token + 1 >= args.Length || !Guid.TryParseExact(args[token+1], "N", out var id))
                return 2;
            using var running = EventWaitHandle.OpenExisting(name + "-" + id.ToString("N"));
            using var guard = new Mutex(false, name + "-ui", out bool unique);
            if (!unique) return 2;
            using var form = new Dashboard(external, port, wake, running,
                args.Contains("--paused"), args.Contains("--recovered"));
            if(args.Contains("--settings"))form.SwitchView(6);
#if DEBUG
            if (probe) AttachProbe(form, args, running);
#endif
            Application.Run(form);
            return Environment.ExitCode;
        }
        if (!first) { wake.Set(); return 0; }

        int retries = 0;
        int[] delay = [1000, 3000, 8000];
        while (true)
        {
            string key = Guid.NewGuid().ToString("N");
            using var active = new EventWaitHandle(false, EventResetMode.ManualReset, name + "-" + key);
            string exe = Environment.ProcessPath!;
            var start = new ProcessStartInfo(exe) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            start.ArgumentList.Add("--dashboard");
            start.ArgumentList.Add(key);
            if (external) start.ArgumentList.Add("--https");
            if(args.Contains("--settings"))start.ArgumentList.Add("--settings");
            if (retries > 0) start.ArgumentList.Add("--recovered");
            else if (args.Contains("--paused")) start.ArgumentList.Add("--paused");
#if DEBUG
            if (probe) start.ArgumentList.Add("--recovery-check");
#endif
            var timer = Stopwatch.StartNew();
            using var child = Process.Start(start)!;
            child.WaitForExit();
            bool restart = child.ExitCode != 0 && active.WaitOne(0) && !Environment.HasShutdownStarted;
#if DEBUG
            if (probe)
            {
                Console.WriteLine($"Attempt {retries+1} exit {child.ExitCode} restart {restart}");
                if (retries == 0 && (child.ExitCode != 51 || !restart)) return 1;
                if (retries == 1) return child.ExitCode == 52 && !restart ? 0 : 1;
            }
#endif
            if (!restart) return child.ExitCode;
            if (timer.Elapsed.TotalMinutes >= 5) retries = 0;
            if (retries >= delay.Length)
            {
                MessageBox.Show("The server stopped after three recovery attempts. Open it again to retry.",
                    "RelayHub", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
            Thread.Sleep(delay[retries++]);
        }
    }

#if DEBUG
    static void AttachProbe(Dashboard form, string[] args, EventWaitHandle active)
    {
        form.ShowInTaskbar = false;
        form.Opacity = 0;
        form.Shown += async (_,_) => {
            await Task.Delay(1200);
            if (!form.IsRunning || !active.WaitOne(0)) Environment.Exit(50);
            if (!args.Contains("--recovered"))
            {
                if (Run(["--recovery-check"]) != 0) Environment.Exit(53);
                Environment.Exit(51); // unexpected exit while listening
            }
            await form.ToggleAsync();
            Environment.Exit(52); // unexpected exit after deliberate Stop
        };
    }
#endif
}

