using System.Diagnostics;
using Xunit;

namespace ConnectorParserStudio.Tests;

/// <summary>
/// Launches the native Avalonia UI regression program. It opens real windows, so it needs a desktop
/// session (on Linux CI, run under xvfb-run).
/// </summary>
public sealed class UiRegressionTests
{
    [Fact]
    public async Task NativeUiRegressionChecks()
    {
        if (OperatingSystem.IsLinux() &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")) &&
            string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            Assert.Skip("No display available; run under xvfb-run to include the UI checks.");

        // bin/<Configuration>/net10.0 of this project -> the same folder of the UI test project.
        var output = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string framework = output.Name, configuration = output.Parent!.Name;
        string projects = output.Parent!.Parent!.Parent!.Parent!.FullName;
        string program = Path.Combine(projects, "ParserDesigner.CrossPlatform.Tests", "bin", configuration, framework,
            "ParserDesigner.CrossPlatform.Tests.dll");
        Assert.True(File.Exists(program), "UI regression program not built: " + program);

        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(program)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(program);
        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
        Assert.True(process.ExitCode == 0, $"Exit code {process.ExitCode}\n{await stdout}\n{await stderr}");
    }
}
