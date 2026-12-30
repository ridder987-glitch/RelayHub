internal static class SignIn
{
    private static string Shortcut => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup, Environment.SpecialFolderOption.Create),
        "RelayHub.lnk");
    public static bool Enabled => File.Exists(Shortcut);

    public static void Toggle()
    {
        string file = Shortcut;
        string exe = Environment.ProcessPath!;
        if (!Path.IsPathFullyQualified(file) ||
            !Path.GetFileName(exe).Equals("RelayHub.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Use the installed server executable to change startup.");
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true)!)!;
        dynamic link = shell.CreateShortcut(file);
        if (File.Exists(file))
        {
            if (!String.Equals((string)link.TargetPath, exe, StringComparison.OrdinalIgnoreCase)
                || (string)link.Arguments != "--https")
                throw new InvalidOperationException("A different startup shortcut already uses this name.");
            File.Delete(file);
            return;
        }
        link.TargetPath = exe;
        link.WorkingDirectory = Path.GetDirectoryName(exe);
        link.Arguments = "--https";
        link.Description = "Open the multiplayer dashboard and start HTTPS when you sign in.";
        link.Save();
        if (!File.Exists(file)) throw new IOException("Could not save the startup shortcut.");
    }
}

