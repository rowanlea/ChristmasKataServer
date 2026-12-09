using System.Security.Cryptography;
using System.Text;
using WebAPI.Service;

namespace WebAPI.API;

public static class AdminKey
{
    public const string Header = "X-Admin-Key";

    private const string Setting = "Admin:Key";

    /// <summary>Nothing limits how often a key can be tried, so a short key could be guessed.</summary>
    public const int MinLength = 20;

    /// <summary>Admin is off until an organiser key of at least <see cref="MinLength"/> characters is configured.</summary>
    public static bool IsConfigured(IConfiguration configuration) => Configured(configuration) is not null;

    public static bool IsTooShort(IConfiguration configuration) =>
        configuration[Setting]?.Trim() is { Length: > 0 and < MinLength };

    public static bool Matches(IConfiguration configuration, string? given) =>
        Configured(configuration) is { } key && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(given ?? ""), Encoding.UTF8.GetBytes(key));

    // Trimmed, because a space pasted around the value in a portal can never be typed back.
    private static string? Configured(IConfiguration configuration) =>
        configuration[Setting]?.Trim() is { Length: >= MinLength } key ? key : null;
}

public static class AdminEndpoints
{
    public static void MapAdminEndpoints(this WebApplication app)
    {
        var admin = app.MapGroup("/admin")
            .WithMetadata(new SkipTeamValidationAttribute())
            .AddEndpointFilter(async (context, next) =>
            {
                var http = context.HttpContext;
                var configuration = http.RequestServices.GetRequiredService<IConfiguration>();
                if (!AdminKey.IsConfigured(configuration)) return Results.NotFound();
                if (!AdminKey.Matches(configuration, http.Request.Headers[AdminKey.Header].ToString()))
                    return Bodies.Error(StatusCodes.Status401Unauthorized, "Invalid admin key");
                http.Response.Headers.CacheControl = "no-store";
                return await next(context);
            });

        admin.MapGet("/teams", async (IParticipantRepository repository) =>
                Results.Ok(AdminTeams.Build(await repository.GetScores())))
            .WithName("AdminTeams");

        admin.MapPost("/teams/{teamName}/gates/{round:int}", async (
                string teamName, int round, IParticipantRepository repository, Feed feed, ILogger<Program> logger) =>
            {
                if (await repository.GetParticipantBy(teamName) is null)
                    return Bodies.Error(StatusCodes.Status404NotFound, "unknown team");
                if (!await repository.ClearGate(teamName, round))
                    return Bodies.Error(StatusCodes.Status409Conflict, "team is not waiting at this gate");

                // The gate is already cleared, so a slow feed must not hold the organiser's answer.
                try
                {
                    await feed.PublishTeamsChanged().WaitAsync(KataEndpoints.FeedWait);
                }
                catch (TimeoutException)
                {
                    logger.LogWarning("Feed still writing the gate clear for {Team} on round {Round}; answered without waiting", teamName, round);
                }
                return Results.NoContent();
            })
            .WithName("ClearGate");
    }
}
