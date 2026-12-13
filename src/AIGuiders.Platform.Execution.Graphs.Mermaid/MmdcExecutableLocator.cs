namespace AIGuiders.Platform.Execution.Graphs.Mermaid;

public static class MmdcExecutableLocator
{
    public static string? FindExecutable(string? explicitOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitOverride))
        {
            var full = Path.GetFullPath(explicitOverride.Trim());
            if (File.Exists(full))
            {
                return full;
            }
        }

        var envPath = Environment.GetEnvironmentVariable("MERMAID_CLI_PATH");
        if (!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath.Trim()))
        {
            return Path.GetFullPath(envPath.Trim());
        }

        var candidates = OperatingSystem.IsWindows()
            ? new[] { "mmdc.cmd", "mmdc.exe", "mmdc" }
            : new[] { "mmdc" };

        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVar))
        {
            foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                foreach (var name in candidates)
                {
                    var probe = Path.Combine(dir, name);
                    if (File.Exists(probe))
                    {
                        return probe;
                    }
                }
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var tempMmdc = Path.Combine(Path.GetTempPath(), "mmdc", "node_modules", ".bin", "mmdc.cmd");
            if (File.Exists(tempMmdc))
            {
                return tempMmdc;
            }

            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (!string.IsNullOrWhiteSpace(appData))
            {
                var npmCmd = Path.Combine(appData, "npm", "mmdc.cmd");
                if (File.Exists(npmCmd))
                {
                    return npmCmd;
                }
            }
        }
        else
        {
            var tempMmdc = Path.Combine(Path.GetTempPath(), "mmdc", "node_modules", ".bin", "mmdc");
            if (File.Exists(tempMmdc))
            {
                return tempMmdc;
            }
        }

        return null;
    }

    public static string? FindBrowserExecutable()
    {
        foreach (var envName in new[] { "PUPPETEER_EXECUTABLE_PATH", "CHROME_PATH" })
        {
            var envVal = Environment.GetEnvironmentVariable(envName);
            if (!string.IsNullOrWhiteSpace(envVal) && File.Exists(envVal.Trim()))
            {
                return Path.GetFullPath(envVal.Trim());
            }
        }

        if (OperatingSystem.IsWindows())
        {
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var pfx86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var winCandidates = new[]
            {
                Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(pfx86, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(localApp, "Google", "Chrome", "Application", "chrome.exe"),
                Path.Combine(pfx86, "Microsoft", "Edge", "Application", "msedge.exe"),
                Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"),
            };
            foreach (var c in winCandidates)
            {
                if (!string.IsNullOrWhiteSpace(c) && File.Exists(c))
                {
                    return c;
                }
            }
        }
        else
        {
            var unixCandidates = new[]
            {
                "/usr/bin/google-chrome",
                "/usr/bin/chromium",
                "/usr/bin/chromium-browser",
                "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
                "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
            };
            foreach (var c in unixCandidates)
            {
                if (File.Exists(c))
                {
                    return c;
                }
            }
        }

        return null;
    }
}
