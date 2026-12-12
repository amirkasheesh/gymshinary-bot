using Gymshinary.Bot.Configuration;
using Gymshinary.Bot.Services;
using Microsoft.Extensions.Options;
using Npgsql;
using Telegram.Bot;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);
builder.Services.Configure<BotConfiguration>(builder.Configuration.GetRequiredSection("BotConfiguration"));
builder.Services.Configure<OperatorConfiguration>(builder.Configuration.GetSection("OperatorConfiguration"));
var connectionString = builder.Configuration.GetConnectionString("Gymshinary");
if (string.IsNullOrWhiteSpace(connectionString))
    throw new InvalidOperationException("Настройте ConnectionStrings:Gymshinary вне Git.");
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
builder.Services.AddSingleton<PostgresWorkoutRepository>();
builder.Services.AddSingleton<IWorkoutRepository>(sp => sp.GetRequiredService<PostgresWorkoutRepository>());
builder.Services.AddScoped<WorkoutService>();
builder.Services.AddScoped<IWorkoutService>(sp => sp.GetRequiredService<WorkoutService>());
builder.Services.AddScoped<IOperatorWorkoutService>(sp => sp.GetRequiredService<WorkoutService>());
builder.Services.AddScoped<WorkoutCommandRouter>();
builder.Services.AddSingleton<ITelegramBotClient>(sp =>
{
    var token = sp.GetRequiredService<IOptions<BotConfiguration>>().Value.BotToken;
    try { return new TelegramBotClient(token); }
    catch (Exception) { throw new InvalidOperationException("Проверьте конфигурацию Telegram-токена вне Git."); }
});
var telegramEnabled = builder.Configuration.GetValue("BotConfiguration:Enabled", true);
if (telegramEnabled) builder.Services.AddHostedService<TelegramBotService>();
var app = builder.Build();
try
{
    await app.Services.GetRequiredService<PostgresWorkoutRepository>().InitializeAsync();
}
catch (Exception)
{
    // Do not log exceptions/connection strings from the provider.
    app.Logger.LogError("Не удалось подготовить PostgreSQL. Проверьте конфигурацию и доступность БД.");
    Environment.ExitCode = 1;
    return;
}
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Cache-Control"] = "no-store";
    await next(context);
});
app.MapGet("/health", () => Results.Ok(new { status = "running", telegramEnabled }));
await app.RunAsync();
