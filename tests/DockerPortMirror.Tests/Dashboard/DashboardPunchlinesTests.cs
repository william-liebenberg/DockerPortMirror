using DockerPortMirror.Dashboard;

namespace DockerPortMirror.Tests.Dashboard;

public sealed class DashboardPunchlinesTests
{
    [Fact]
    public void Selection_can_pair_every_general_entry_with_every_aspire_entry()
    {
        string[] general =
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
        string[] aspire =
        [
            "Run Docker on the Mac and Aspire on Windows, and localhost still works.",
            "Aspire on Windows, Docker on the Mac, localhost in between.",
            "Aspire looks for its containers on localhost. Now it finds them there.",
            "Keep Docker on the Mac and Aspire on Windows. The dashboard links still work.",
            "No nested Docker VM. Your Aspire resources still come up healthy.",
            "Docker Desktop on the Mac, Aspire in Parallels, and nothing to tunnel by hand.",
        ];

        for (var g = 0; g < general.Length; g++)
        {
            for (var a = 0; a < aspire.Length; a++)
            {
                var random = new FixedRandom((general.Length, g), (aspire.Length, a));

                Assert.Equal(new DashboardPunchline(general[g], aspire[a]), DashboardPunchlines.Select(random));
                Assert.Empty(random.Draws);
            }
        }
    }

    private sealed class FixedRandom(params (int Bound, int Index)[] draws) : Random
    {
        public Queue<(int Bound, int Index)> Draws { get; } = new(draws);

        public override int Next(int maxValue)
        {
            var (bound, index) = Draws.Dequeue();
            Assert.Equal(bound, maxValue);
            return index;
        }
    }
}
