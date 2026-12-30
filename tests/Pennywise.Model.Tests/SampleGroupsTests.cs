using System.Text.Json;
using Pennywise.Core;
using Pennywise.Measure;

namespace Pennywise.Model.Tests;

public sealed class SampleGroupsTests
{
    private static readonly Samples Samples = Measure.Samples.Read(File.ReadAllText(Find("samples/groups.json")));

    [Fact]
    public void The_sample_groups_have_right_answers_that_exist()
    {
        var lines = Samples.Lines.Select(line => line.ToBudgetLine()).ToList();
        var ids = PaymentPrompt.Offered(lines, Samples.Date).Select(line => line.Id).ToList();

        Assert.InRange(Samples.Groups.Count, 20, 30);
        Assert.Equal(Samples.Lines.Count, ids.Distinct().Count());
        Assert.All(Samples.Groups, group =>
        {
            Assert.Equal(group.Right.Kind == ProposalKind.Lines, group.Right.LineIds.Count > 0);
            Assert.Subset(ids.ToHashSet(), group.Right.LineIds.ToHashSet());
            AssertShape(group.Payment);
        });
        Assert.All(Samples.Examples, example => AssertShape(example.Group));
        Assert.Equal(Enum.GetValues<ProposalKind>(), Samples.Groups.Select(group => group.Right.Kind).Distinct().Order());
    }

    [Fact]
    public async Task The_measurement_counts_right_and_wrong_at_each_limit()
    {
        var answers = new Queue<(string Kind, long[] Ids, int Chance)>(
        [
            ("posten", [1], 95),
            ("posten", [1], 85),
            ("posten", [3], 60),
            ("weet niet", [], 100),
        ]);
        var samples = Samples with { Groups = Samples.Groups.Take(5).ToList() };
        var output = new StringWriter();

        var finished = await Measurement.Run(samples, (_, _, _) =>
        {
            ModelAnswer answer = answers.TryDequeue(out var next)
                ? new ModelAnswer.Json(JsonSerializer.SerializeToElement(
                    new { reden = "x", soort = next.Kind, posten = next.Ids, kans = next.Chance }))
                : new ModelAnswer.Unusable("the answer of the model was cut off");
            return Task.FromResult(answer);
        }, output);

        Assert.True(finished);
        var printed = output.ToString();
        Assert.Contains("Groups: 5. Unusable answers: 1.", printed);
        Assert.Contains("At 90: 1 right, 0 wrong.", printed);
        Assert.Contains("At 80: 1 right, 1 wrong.", printed);
        Assert.Contains("At 60: 2 right, 1 wrong.", printed);
    }

    [Fact]
    public async Task The_measurement_stops_when_the_model_is_away()
    {
        var output = new StringWriter();

        var finished = await Measurement.Run(
            Samples, (_, _, _) => Task.FromResult<ModelAnswer>(new ModelAnswer.Away("the model cannot be reached")), output);

        Assert.False(finished);
        Assert.Equal("Stopped: the model cannot be reached.", output.ToString().Trim());
    }

    private static void AssertShape(PaymentGroup group)
    {
        Assert.NotEmpty(group.Holder);
        Assert.NotEmpty(group.Method);
        Assert.NotEmpty(group.Amounts);
        Assert.NotEmpty(group.Descriptions);
        Assert.NotEmpty(group.Months);
        Assert.All(group.Months, month => Assert.InRange(month, 1, 12));
        Assert.True(group.Count >= group.Amounts.Count);
    }

    private static string Find(string path)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(folder.FullName, "Pennywise.slnx")))
            folder = folder.Parent!;
        return Path.Combine(folder.FullName, path);
    }
}
