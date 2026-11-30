using System.Diagnostics;
using DockerPortMirror.Cli;

namespace DockerPortMirror.Tests.Cli;

public sealed class ThemeStartupTests
{
    [Theory]
    [InlineData(false, "{", "Malformed JSON")]
    [InlineData(true, """{"Title":"red"}""", "Property 'Title'")]
    [InlineData(false, """{"Title":"\uD800"}""", "Property 'Title' contains invalid Unicode")]
    [InlineData(true, """{"\uDC00":"#123456"}""", "A property name contains invalid Unicode")]
    public async Task Invalid_theme_is_reported_before_configuration_or_mirroring(bool noDashboard, string json, string message)
    {
        var token = TestContext.Current.CancellationToken;
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var theme = Path.Combine(directory.FullName, "theme.json");
            var config = Path.Combine(directory.FullName, "config.json");
            File.WriteAllText(theme, json);
            File.WriteAllText(config, "not JSON");

            var startInfo = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
            {
                WorkingDirectory = directory.FullName,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            foreach (var argument in new[] { typeof(MirrorCommand).Assembly.Location, "--theme", "theme.json", "--config", "config.json" })
                startInfo.ArgumentList.Add(argument);
            if (noDashboard)
                startInfo.ArgumentList.Add("--no-dashboard");

            using var process = Process.Start(startInfo)!;
            var stdout = process.StandardOutput.ReadToEndAsync(token);
            var stderr = process.StandardError.ReadToEndAsync(token);
            await process.WaitForExitAsync(token);

            Assert.Equal(1, process.ExitCode);
            Assert.Empty(await stdout);
            var error = await stderr;
            Assert.Contains("Invalid dashboard theme", error, StringComparison.Ordinal);
            Assert.Contains(theme, error, StringComparison.Ordinal);
            Assert.Contains(message, error, StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
