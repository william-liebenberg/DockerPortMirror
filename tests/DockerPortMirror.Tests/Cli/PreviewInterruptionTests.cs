using System.Diagnostics;
using System.Globalization;

namespace DockerPortMirror.Tests.Cli;

public sealed class PreviewInterruptionTests
{
    [Theory]
    [InlineData("-INT")]
    [InlineData("-TERM")]
    public async Task Interrupting_preview_stops_discovery_without_printing_a_plan(string signal)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
        {
            Assert.Skip("This test sends Unix signals.");
            return;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var docker = Path.Combine(directory.FullName, "docker");
            var pidFile = Path.Combine(directory.FullName, "docker.pid");
            // Publish the PID atomically once discovery starts, then stay busy without changing PID.
            await File.WriteAllTextAsync(docker, "#!/bin/sh\nprintf '%s\\n' \"$$\" > docker.tmp\n/bin/mv docker.tmp docker.pid\nexec /bin/sleep 60\n", timeout.Token);
            File.SetUnixFileMode(docker, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var config = Path.Combine(directory.FullName, "config.json");
            await File.WriteAllTextAsync(config, "{}", timeout.Token);

            var executable = Path.Combine(AppContext.BaseDirectory, "DockerPortMirror");
            var startInfo = new ProcessStartInfo(executable, ["--dry-run", "--json", "--config", config, "--context", "remote"])
            {
                UseShellExecute = false,
                WorkingDirectory = directory.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            startInfo.Environment["PATH"] = directory.FullName + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
            using var preview = Process.Start(startInfo)!;
            Process? discovery = null;
            try
            {
                var stdout = preview.StandardOutput.ReadToEndAsync(timeout.Token);
                var stderr = preview.StandardError.ReadToEndAsync(timeout.Token);
                while (!File.Exists(pidFile) && !preview.HasExited)
                    await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
                Assert.True(File.Exists(pidFile), "Preview exited before starting discovery.");
                var pid = int.Parse(await File.ReadAllTextAsync(pidFile, timeout.Token), CultureInfo.InvariantCulture);
                discovery = Process.GetProcessById(pid);

                using var kill = Process.Start(new ProcessStartInfo("/bin/kill", [signal, preview.Id.ToString(CultureInfo.InvariantCulture)])
                {
                    UseShellExecute = false,
                })!;
                await kill.WaitForExitAsync(timeout.Token);
                Assert.Equal(0, kill.ExitCode);
                await preview.WaitForExitAsync(timeout.Token);

                Assert.True(discovery.HasExited, "Discovery is still running after preview exited.");
                Assert.Equal(1, preview.ExitCode);
                Assert.Empty(await stdout);
                Assert.Contains("Preview cancelled.", await stderr, StringComparison.Ordinal);
            }
            finally
            {
                using (discovery)
                {
                    if (discovery is { HasExited: false })
                        discovery.Kill();
                }
                if (!preview.HasExited)
                    preview.Kill(entireProcessTree: true);
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
