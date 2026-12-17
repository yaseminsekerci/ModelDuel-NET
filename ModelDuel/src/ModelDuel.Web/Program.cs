using ModelDuel.Application;
using ModelDuel.Application.Models;
using ModelDuel.Core;
using ModelDuel.Providers;
using ModelDuel.Web.Hubs;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllersWithViews();
builder.Services.AddSignalR();

builder.Services.AddSingleton<IModelProvider, MockModelProvider>();
builder.Services.AddHttpClient<IModelProvider, OpenAiProvider>();
builder.Services.AddHttpClient<GeminiProvider>();
builder.Services.AddTransient<IModelProvider>(sp => sp.GetRequiredService<GeminiProvider>());

builder.Services.AddScoped<DuelService>();
builder.Services.AddSingleton<DuelHistoryService>();
builder.Services.AddSingleton<LeaderboardService>();
builder.Services.AddSingleton<DuelCancellationRegistry>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthorization();

app.MapGet(
    "/api/models",
    (DuelService duelService) => Results.Ok(duelService.GetAvailableModels()));

app.MapPost(
    "/api/providers/gemini/verify",
    async (
        GeminiKeyCheckRequest body,
        GeminiProvider geminiProvider,
        CancellationToken cancellationToken) =>
    {
        var (isValid, models, message) = await geminiProvider.VerifyKeyAsync(body.ApiKey, cancellationToken);
        return Results.Ok(new { isValid, models, message });
    });

app.MapGet(
    "/api/history",
    (DuelHistoryService historyService) => Results.Ok(new
    {
        stats = historyService.GetStats(),
        entries = historyService.GetRecent()
    }));

app.MapGet(
    "/api/leaderboard",
    (LeaderboardService leaderboard) => Results.Ok(leaderboard.GetStandings()));

app.MapPost(
    "/api/leaderboard/vote",
    (VoteRequest vote, LeaderboardService leaderboard) =>
    {
        if (vote is null ||
            string.IsNullOrWhiteSpace(vote.WinnerModelId) ||
            string.IsNullOrWhiteSpace(vote.LoserModelId))
        {
            return Results.BadRequest(new { error = "Winner and loser model IDs are required." });
        }

        leaderboard.RecordVote(vote);
        return Results.Ok(leaderboard.GetStandings());
    });

app.MapDelete(
    "/api/leaderboard",
    (LeaderboardService leaderboard) =>
    {
        leaderboard.Reset();
        return Results.Ok(leaderboard.GetStandings());
    });

app.MapPost(
    "/api/duels",
    async (
        DuelRequest request,
        DuelService duelService,
        DuelHistoryService historyService,
        CancellationToken cancellationToken) =>
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Prompt))
        {
            return Results.BadRequest(new { error = "Prompt cannot be empty." });
        }

        if (request.Targets is null || request.Targets.Count == 0)
        {
            return Results.BadRequest(new { error = "At least one model target is required." });
        }

        try
        {
            var result = await duelService.RunDuelAsync(request, cancellationToken: cancellationToken);
            var entry = historyService.Record(result);
            return Results.Ok(new { result, entry, stats = historyService.GetStats() });
        }
        catch (ArgumentOutOfRangeException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
    });

app.MapHub<DuelHub>("/hubs/duel");

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}");

app.Run();

public sealed record GeminiKeyCheckRequest(string? ApiKey);
