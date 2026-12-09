using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using WebAPI.API;
using WebAPI.Database;
using WebAPI.Kata.Puzzles;
using WebAPI.Scoring;
using WebAPI.Service;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.WriteIndented = true;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);

if (builder.Configuration["Storage:Provider"] == "InMemory")
{
    builder.Services.AddSingleton<IParticipantRepository, ParticipantRepository>();
    builder.Services.AddSingleton<InMemoryChallengeStore>();
    builder.Services.AddSingleton<IChallengeStore>(sp => sp.GetRequiredService<InMemoryChallengeStore>());
    builder.Services.AddSingleton<IFeedStore, InMemoryFeedStore>();
}
else
{
    builder.Services.AddSingleton<ICosmosDbClient, CosmosDbClient>();
    builder.Services.AddSingleton<CosmosParticipantRepository>();
    builder.Services.AddSingleton<IParticipantRepository>(sp => sp.GetRequiredService<CosmosParticipantRepository>());
    builder.Services.AddSingleton<CosmosChallengeStore>();
    builder.Services.AddSingleton<IChallengeStore>(sp => sp.GetRequiredService<CosmosChallengeStore>());
    builder.Services.AddSingleton<CosmosFeedStore>();
    builder.Services.AddSingleton<IFeedStore>(sp => sp.GetRequiredService<CosmosFeedStore>());
}

builder.Services.AddSingleton<IChallengeGenerator, ChallengeGenerator>();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
        await context.HttpContext.Response.WriteAsJsonAsync(new { error = "Too many requests, slow down" }, token);
    AddTeamLimit(options, "challenges", 30);
    AddTeamLimit(options, "submissions", 30);
    AddTeamLimit(options, "shows", 10);
});
builder.Services.AddSingleton<Feed>();
builder.Services.AddSingleton<LeaderboardCache>();
builder.Services.AddHostedService<FeedPump>();

builder.Services.AddRazorPages();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
var app = builder.Build();

if (app.Services.GetService<CosmosParticipantRepository>() is { } cosmosRepository)
{
    await cosmosRepository.EnsureCreated();
    await app.Services.GetRequiredService<CosmosChallengeStore>().EnsureCreated();
    await app.Services.GetRequiredService<CosmosFeedStore>().EnsureCreated();
}

await app.Services.GetRequiredService<Feed>().InitialiseAsync(app.Services.GetRequiredService<IParticipantRepository>());

if (AdminKey.IsTooShort(app.Configuration))
    app.Logger.LogWarning("Admin:Key is shorter than {MinLength} characters, so the admin page is off", AdminKey.MinLength);

app.UseExceptionHandler(handler => handler.Run(context =>
    context.Response.WriteAsJsonAsync(new { error = "internal error" })));
app.UseDefaultFiles();
// Without this, browsers reuse old scripts and styles for hours after a deploy.
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context => context.Context.Response.Headers.CacheControl = "no-cache",
});
app.UseMiddleware<AuthenticationMiddleware>();
app.UseRateLimiter();

app.UseHttpsRedirection();

app.MapGet("/register/{teamName}", async (
    IParticipantRepository participantRepository, LeaderboardCache leaderboard, Feed feed, [FromRoute] string teamName) =>
{
    if (!TeamNames.IsValid(teamName))
    {
        return Results.BadRequest(new { error = "Team name must be 1-24 characters: letters, digits and hyphens, starting with a letter or digit" });
    }

    var participantIsAlreadyRegistered = await participantRepository.GetParticipantBy(teamName) != null;
    var secret = participantIsAlreadyRegistered ? null : await participantRepository.Create(teamName);
    if (secret is not null)
    {
        leaderboard.Invalidate();
        await feed.PublishTeamsChanged();
    }

    return secret is null
        ? Results.BadRequest(new { error = "Team name already exists" })
        : Results.Ok(secret);
})
.WithName("Register")
.WithMetadata(new SkipTeamValidationAttribute());

app.MapKataEndpoints();
app.MapFeedEndpoints();
app.MapShowEndpoints();
app.MapAdminEndpoints();
app.MapRazorPages().WithMetadata(new SkipTeamValidationAttribute());

app.Run();

static void AddTeamLimit(RateLimiterOptions options, string policy, int permits) =>
    options.AddPolicy(policy, context => RateLimitPartition.GetFixedWindowLimiter(
        context.Request.Headers["X-Team-Name"].ToString(),
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permits,
            Window = TimeSpan.FromMinutes(5),
            QueueLimit = 0,
        }));

public partial class Program;

public static partial class TeamNames
{
    // Unanchored so the team page can use it as a browser regex too. The hyphen is escaped
    // because browsers compile with the v flag, where a bare - in a class is an error.
    public const string Pattern = @"[A-Za-z0-9][A-Za-z0-9\-]{0,23}";

    [GeneratedRegex("^" + Pattern + @"\z")]
    private static partial Regex Matcher();

    public static bool IsValid(string name) => Matcher().IsMatch(name);
}
