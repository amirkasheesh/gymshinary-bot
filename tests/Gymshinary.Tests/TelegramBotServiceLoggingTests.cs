using Gymshinary.Bot.Services;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;
using Xunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Gymshinary.Bot.Configuration;
using Telegram.Bot.Types.Enums;

namespace Gymshinary.Tests;

public class TelegramBotServiceLoggingTests
{
    private static ServiceProvider BuildServices()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IWorkoutRepository, InMemoryWorkoutRepository>();
        services.AddSingleton(Options.Create(new OperatorConfiguration()));
        services.AddScoped<WorkoutService>();
        services.AddScoped<IWorkoutService>(sp => sp.GetRequiredService<WorkoutService>());
        services.AddScoped<IOperatorWorkoutService>(sp => sp.GetRequiredService<WorkoutService>());
        services.AddScoped<WorkoutCommandRouter>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task HandleUpdateAsync_DoesNotLogRawMessageText_WhenSensitiveMessageReceived()
    {
        var botClient = new TestTelegramBotClient();
        var logger = new TestLogger<TelegramBotService>();
        using var provider = BuildServices();
        var service = new TelegramBotService(botClient, logger, provider.GetRequiredService<IServiceScopeFactory>());

        const string sensitiveWorkoutText = "Жим лежа 100кг на 5 повторений";
        var update = new Update
        {
            Message = new Message
            {
                Id = 42,
                Text = sensitiveWorkoutText,
                Chat = new Chat { Id = 987654321, Type = ChatType.Private },
                From = new User { Id = 987654321, FirstName = "A" }
            }
        };

        await service.HandleUpdateAsync(botClient, update, CancellationToken.None);

        Assert.NotEmpty(logger.Entries);
        Assert.DoesNotContain(logger.Entries, entry => entry.Contains(sensitiveWorkoutText));

        var sentRequest = Assert.Single(botClient.SentRequests);
        var sendMessageRequest = Assert.IsType<SendMessageRequest>(sentRequest);
        Assert.Equal(987654321, sendMessageRequest.ChatId.Identifier);
        Assert.Contains("Неизвестная команда", sendMessageRequest.Text);
    }

    [Fact]
    public async Task HandleUpdateAsync_SendsExpectedResponse_ForStartCommand()
    {
        var botClient = new TestTelegramBotClient();
        var logger = new TestLogger<TelegramBotService>();
        using var provider = BuildServices();
        var service = new TelegramBotService(botClient, logger, provider.GetRequiredService<IServiceScopeFactory>());

        var update = new Update
        {
            Message = new Message
            {
                Id = 1,
                Text = "/start",
                Chat = new Chat { Id = 12345, Type = ChatType.Private },
                From = new User { Id = 12345, FirstName = "A" }
            }
        };

        await service.HandleUpdateAsync(botClient, update, CancellationToken.None);

        var sentRequest = Assert.Single(botClient.SentRequests);
        var sendMessageRequest = Assert.IsType<SendMessageRequest>(sentRequest);
        Assert.Equal(12345, sendMessageRequest.ChatId.Identifier);
        Assert.Contains("Добро пожаловать", sendMessageRequest.Text);
    }

    [Fact]
    public async Task HandleUpdateAsync_SendsExpectedResponse_ForHelpCommand()
    {
        var botClient = new TestTelegramBotClient();
        var logger = new TestLogger<TelegramBotService>();
        using var provider = BuildServices();
        var service = new TelegramBotService(botClient, logger, provider.GetRequiredService<IServiceScopeFactory>());

        var update = new Update
        {
            Message = new Message
            {
                Id = 2,
                Text = "/help",
                Chat = new Chat { Id = 12345, Type = ChatType.Private },
                From = new User { Id = 12345, FirstName = "A" }
            }
        };

        await service.HandleUpdateAsync(botClient, update, CancellationToken.None);

        var sentRequest = Assert.Single(botClient.SentRequests);
        var sendMessageRequest = Assert.IsType<SendMessageRequest>(sentRequest);
        Assert.Equal(12345, sendMessageRequest.ChatId.Identifier);
        Assert.Contains("Доступные команды", sendMessageRequest.Text);
    }
    [Fact]
    public async Task ErrorHandler_DoesNotLogRawExceptionOrSecret()
    {
        var botClient = new TestTelegramBotClient();
        var logger = new TestLogger<TelegramBotService>();
        using var provider = BuildServices();
        var service = new TelegramBotService(botClient, logger, provider.GetRequiredService<IServiceScopeFactory>());
        const string sentinel = "SYNTHETIC_SECRET_AND_PRIVATE_INPUT";
        await service.HandleErrorAsync(botClient, new InvalidOperationException(sentinel), default, CancellationToken.None);
        Assert.NotEmpty(logger.Entries);
        Assert.DoesNotContain(logger.Entries, x => x.Contains(sentinel));
        Assert.Empty(logger.Exceptions);
    }
}
