using Gymshinary.Bot.Configuration;
using Gymshinary.Bot.Services;
using Microsoft.Extensions.Options;
using Npgsql;

if (Environment.GetEnvironmentVariable("GYMSHINARY_VERIFICATION_ONLY") != "1")
    throw new InvalidOperationException("Verification host requires explicit isolated-test opt-in.");
var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => { options.Limits.MaxRequestBodySize = 8192; options.AddServerHeader = false; });
var credentials = new Dictionary<string, long>(StringComparer.Ordinal);
foreach (var (name, actor) in new[] { ("A", 1001L), ("B", 1002L), ("OPERATOR", 9999L) })
{
    var key = builder.Configuration["Verification:" + name];
    if (string.IsNullOrEmpty(key) || key.Length < 24) throw new InvalidOperationException("Configure isolated test credentials.");
    credentials.Add("Bearer " + key, actor);
}
var connection = builder.Configuration.GetConnectionString("Gymshinary") ?? throw new InvalidOperationException("Configure test database.");
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connection));
builder.Services.AddSingleton<PostgresWorkoutRepository>();
builder.Services.AddSingleton<IWorkoutRepository>(s => s.GetRequiredService<PostgresWorkoutRepository>());
builder.Services.AddSingleton(Options.Create(new OperatorConfiguration { AllowedOperatorIds = [9999] }));
builder.Services.AddScoped<WorkoutService>();
builder.Services.AddScoped<IWorkoutService>(s => s.GetRequiredService<WorkoutService>());
builder.Services.AddScoped<IOperatorWorkoutService>(s => s.GetRequiredService<WorkoutService>());
builder.Services.AddScoped<WorkoutCommandRouter>();
var app = builder.Build();
await app.Services.GetRequiredService<PostgresWorkoutRepository>().InitializeAsync();
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Cache-Control"] = "no-store";
    if (context.Request.Path == "/command")
    {
        if (!credentials.TryGetValue(context.Request.Headers.Authorization.ToString(), out var actor))
        {
            context.Response.StatusCode = 401;
            await context.Response.WriteAsJsonAsync(new { error = "unauthorized" });
            return;
        }
        context.Items["actor"] = actor;
    }
    await next(context);
});
app.MapGet("/health", () => new { status = "verification-only", production = false });
app.MapPost("/command", async (CommandInput input, HttpContext context, WorkoutCommandRouter router) =>
{
    if (input.Text is null || input.Text.Length > 4096) return Results.BadRequest(new { error = "invalid-input" });
    try { return Results.Ok(new { response = await router.ExecuteAsync((long)context.Items["actor"]!, input.Text) }); }
    catch (Exception e) when (e is UnauthorizedAccessException or KeyNotFoundException) { return Results.NotFound(new { error = "not-available" }); }
    catch (ArgumentException) { return Results.BadRequest(new { error = "invalid-input" }); }
    catch (InvalidOperationException) { return Results.Conflict(new { error = "invalid-state" }); }
    catch (Exception) { return Results.Json(new { error = "unconfirmed" }, statusCode: 503); }
});
await app.RunAsync();
record CommandInput(string? Text);
