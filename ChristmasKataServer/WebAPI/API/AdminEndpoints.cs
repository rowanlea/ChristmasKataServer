using System.Security.Cryptography;
using System.Text;
using WebAPI.Service;

namespace WebAPI.API;

public static class AdminKey
{
    public const string Header = "X-Admin-Key";

    private const string Setting = "Admin:Key";

    /// <summary>Admin is off until an organiser key is configured.</summary>
    public static bool IsConfigured(IConfiguration configuration) => !string.IsNullOrEmpty(configuration[Setting]);

    public static bool Matches(IConfiguration configuration, string? given) =>
        IsConfigured(configuration) && CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(given ?? ""), Encoding.UTF8.GetBytes(configuration[Setting]!));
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

                // The gate is already cleared, so a feed failure must not report the clear as failed.
                try
                {
                    await feed.PublishTeamsChanged();
                }
                catch (Exception e)
                {
                    logger.LogWarning(e, "Cleared round {Round} for {Team} but could not tell open pages", round, teamName);
                }
                return Results.NoContent();
            })
            .WithName("ClearGate");
    }
}
