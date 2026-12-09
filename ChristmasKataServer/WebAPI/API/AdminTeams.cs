using WebAPI.Service;

namespace WebAPI.API;

public sealed record WaitingTeam(string TeamName, int Round, string Next, DateTimeOffset? WaitingSince);

public sealed record AdminTeam(string TeamName, string Current, IReadOnlyList<int> ClearedRounds);

public sealed record AdminTeams(List<WaitingTeam> Waiting, List<AdminTeam> Teams)
{
    /// <summary>Teams waiting at a gate, longest wait first and unknown waits last, then every team by name.</summary>
    public static AdminTeams Build(IEnumerable<Participant> participants)
    {
        var teams = participants.OrderBy(p => p.TeamName, StringComparer.Ordinal).ToList();
        var waiting = teams
            .Where(p => p.WaitingAtGate is not null)
            .Select(p => new WaitingTeam(
                p.TeamName, p.WaitingAtGate!.Value, RoundGates.After(p.WaitingAtGate.Value)!.Id, p.WaitingSince))
            .OrderBy(w => w.WaitingSince is null)
            .ThenBy(w => w.WaitingSince)
            .ToList();
        return new AdminTeams(
            waiting,
            teams.Select(p => new AdminTeam(p.TeamName, Progress.Build(p).Next, p.ClearedRounds)).ToList());
    }
}
