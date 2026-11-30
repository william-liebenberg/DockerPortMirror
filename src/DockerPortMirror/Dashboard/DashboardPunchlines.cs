namespace DockerPortMirror.Dashboard;

internal readonly record struct DashboardPunchline(string General, string Aspire);

internal static class DashboardPunchlines
{
    private static readonly string[] General =
    [
        "Remote Docker, local ports.",
        "Your containers live elsewhere. Their ports live on localhost.",
        "Docker over SSH, with the ports on localhost where you expect them.",
        "Every published port, mirrored to localhost, as containers come and go.",
        "Your containers live elsewhere. Their ports come home to localhost.",
        "Containers over there. Ports right here.",
        "Run your containers anywhere. Reach them on localhost.",
        "The containers are remote. The ports don't know that.",
        "Your containers moved out. Their ports didn't.",
    ];

    private static readonly string[] Aspire =
    [
        "Run Docker on the Mac and Aspire on Windows, and localhost still works.",
        "Aspire on Windows, Docker on the Mac, localhost in between.",
        "Aspire looks for its containers on localhost. Now it finds them there.",
        "Keep Docker on the Mac and Aspire on Windows. The dashboard links still work.",
        "No nested Docker VM. Your Aspire resources still come up healthy.",
        "Docker Desktop on the Mac, Aspire in Parallels, and nothing to tunnel by hand.",
    ];

    public static DashboardPunchline Select(Random random) =>
        new(General[random.Next(General.Length)], Aspire[random.Next(Aspire.Length)]);
}
