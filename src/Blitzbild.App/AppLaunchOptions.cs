namespace Blitzbild.App;

public sealed record AppLaunchOptions(bool SoftwareRender, string? InitialFolder, bool SimulateUpdate = false)
{
    public static AppLaunchOptions Parse(string[] args)
    {
        var softwareRender = false;
        var simulateUpdate = false;
        string? initialFolder = null;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--software-render", StringComparison.OrdinalIgnoreCase))
            {
                softwareRender = true;
            }
            else if (string.Equals(arg, "--simulate-update", StringComparison.OrdinalIgnoreCase))
            {
                simulateUpdate = true;
            }
            else if (string.Equals(arg, "--folder", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                initialFolder = args[++i];
            }
            else if (arg.StartsWith("--folder=", StringComparison.OrdinalIgnoreCase))
            {
                initialFolder = arg["--folder=".Length..];
            }
        }

        return new AppLaunchOptions(softwareRender, initialFolder, simulateUpdate);
    }
}
