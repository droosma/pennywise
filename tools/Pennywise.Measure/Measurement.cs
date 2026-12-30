using System.Text.Json;
using Pennywise.Core;
using Pennywise.Model;

namespace Pennywise.Measure;

public static class Measurement
{
    private static readonly int[] Limits = [90, 80, 60];

    public static async Task<bool> Run(
        Samples samples, Func<string, string, JsonElement, Task<ModelAnswer>> ask, TextWriter output)
    {
        var lines = samples.Lines.Select(line => line.ToBudgetLine()).ToList();
        var offered = PaymentPrompt.Offered(lines, samples.Date);
        var results = new List<(Proposal Proposal, bool Right)>();
        var refused = 0;

        foreach (var (group, index) in samples.Groups.Select((group, index) => (group, index + 1)))
        {
            var (system, user, schema) = PaymentPrompt.Make(group.Payment, lines, samples.Examples, samples.Date);
            var answer = await ask(system, user, schema);
            if (answer is ModelAnswer.Away away)
            {
                await output.WriteLineAsync($"Stopped: {away.Reason}.");
                return false;
            }

            var proposal = answer is ModelAnswer.Json json ? PaymentPrompt.Read(json.Value, offered) : null;
            if (proposal is null)
            {
                refused++;
                var why = answer is ModelAnswer.Unusable unusable ? unusable.Reason : "the answer is refused";
                await output.WriteLineAsync($"{index,3}  {group.Payment.Holder}: {why}");
                continue;
            }

            var right = group.Right.Matches(proposal);
            results.Add((proposal, right));
            await output.WriteLineAsync(
                $"{index,3}  {group.Payment.Holder}: {(right ? "right" : "wrong")}, {proposal.Kind} "
                + $"[{string.Join(", ", proposal.LineIds)}] at {proposal.Chance}");
        }

        await output.WriteLineAsync($"Groups: {samples.Groups.Count}. Unusable answers: {refused}.");
        foreach (var limit in Limits)
        {
            var proposed = results
                .Where(result => result.Proposal.Kind != ProposalKind.Unknown && result.Proposal.Chance >= limit)
                .ToList();
            var right = proposed.Count(result => result.Right);
            await output.WriteLineAsync($"At {limit}: {right} right, {proposed.Count - right} wrong.");
        }

        return true;
    }
}
