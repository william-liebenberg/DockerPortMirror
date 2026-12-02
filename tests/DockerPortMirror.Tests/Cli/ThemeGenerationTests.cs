using DockerPortMirror.Cli;
using DockerPortMirror.Dashboard;

namespace DockerPortMirror.Tests.Cli;

public sealed class ThemeGenerationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_theme_uses_exclusive_creation_when_hard_links_are_unavailable(bool competingWriter)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "theme.json");
            const string competingTheme = """{"Background":"#123456"}""";
            using var error = new StringWriter();
            var exitCode = await ThemeGeneration.RunAsync(path, error, DashboardTheme.WriteDefault, (stagedPath, destinationPath) =>
            {
                Assert.Equal(path, destinationPath);
                Assert.Equal(DashboardTheme.Default, DashboardTheme.Load(new FileInfo(stagedPath)));
                if (competingWriter)
                {
                    // Simulate another writer winning publication after staging.
                    using var stream = new FileStream(destinationPath, FileMode.CreateNew, FileAccess.Write);
                    using var writer = new StreamWriter(stream);
                    writer.Write(competingTheme);
                }

                return false;
            });

            Assert.Equal(path, Assert.Single(Directory.EnumerateFileSystemEntries(directory.FullName)));
            if (competingWriter)
            {
                Assert.Equal(1, exitCode);
                Assert.Contains(path, error.ToString(), StringComparison.Ordinal);
                Assert.Equal(competingTheme, File.ReadAllText(path));
            }
            else
            {
                Assert.Equal(0, exitCode);
                Assert.Empty(error.ToString());
                Assert.Equal(DashboardTheme.Default, DashboardTheme.Load(new FileInfo(path)));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
