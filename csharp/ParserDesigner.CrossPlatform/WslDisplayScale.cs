using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ParserDesigner.CrossPlatform;

/// <summary>
/// WSLg does not pass the Windows display scale (for example 150%) to Linux applications, so under WSL the
/// interface would render at 100% and look smaller than the Windows build. Before Avalonia starts, read the
/// Windows scale (HKCU\Control Panel\Desktop\WindowMetrics\AppliedDPI) through Windows interop and apply it
/// with AVALONIA_GLOBAL_SCALE_FACTOR. An explicitly set AVALONIA_GLOBAL_SCALE_FACTOR always wins; outside WSL,
/// or when Windows cannot be queried, nothing changes.
/// </summary>
internal static class WslDisplayScale
{
    internal const string ScaleVariable = "AVALONIA_GLOBAL_SCALE_FACTOR";

    public static void Apply()
    {
        if (!OperatingSystem.IsLinux() || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WSL_DISTRO_NAME")) ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(ScaleVariable)))
            return;
        try
        {
            if (QueryAppliedDpi() is { } output && ScaleFromRegOutput(output) is { } scale)
                Environment.SetEnvironmentVariable(ScaleVariable, scale.ToString("0.##", CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            // Windows interop disabled or reg.exe unavailable: keep the default scale.
        }
    }

    /// <summary>Parses reg.exe output ("AppliedDPI    REG_DWORD    0x90"); returns the scale when it is not 100%.</summary>
    internal static double? ScaleFromRegOutput(string output)
    {
        var match = Regex.Match(output, @"AppliedDPI\s+REG_DWORD\s+0x([0-9a-fA-F]+)", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!match.Success || !int.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int dpi))
            return null;
        double scale = Math.Round(dpi / 96.0, 2);
        return scale is > 1.0 and <= 4.0 ? scale : null;
    }

    private static string? QueryAppliedDpi()
    {
        // WSL normally appends the Windows PATH; fall back to the default system folder when it does not.
        string reg = File.Exists("/mnt/c/Windows/System32/reg.exe") ? "/mnt/c/Windows/System32/reg.exe" : "reg.exe";
        var start = new ProcessStartInfo(reg)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in new[] { "query", @"HKCU\Control Panel\Desktop\WindowMetrics", "/v", "AppliedDPI" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start);
        if (process is null)
            return null;
        var output = process.StandardOutput.ReadToEndAsync();
        if (!process.WaitForExit(3000))
        {
            process.Kill(entireProcessTree: true);
            return null;
        }
        return process.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
    }
}
