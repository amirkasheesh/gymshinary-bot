using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace Gymshinary.Bot.Services;

public sealed class TelegramBotService(
    ITelegramBotClient botClient, ILogger<TelegramBotService> logger, IServiceScopeFactory scopes) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await botClient.SetMyCommands(new[]
            {
                new BotCommand { Command = "start", Description = "Начало работы" },
                new BotCommand { Command = "help", Description = "Список доступных команд" },
                new BotCommand { Command = "programs", Description = "Мои программы" },
                new BotCommand { Command = "active", Description = "Активная тренировка" },
                new BotCommand { Command = "sessions", Description = "История сессий" }
            }, cancellationToken: stoppingToken);
            botClient.StartReceiving(updateHandler: HandleUpdateAsync, errorHandler: HandleErrorAsync,
                receiverOptions: new ReceiverOptions { AllowedUpdates = new[] { UpdateType.Message } }, cancellationToken: stoppingToken);
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception)
        {
            // Exceptions from Telegram may contain URLs with token or user data.
            logger.LogError("Не удалось запустить Telegram-адаптер.");
            // Stop the host via a sanitized exception, not the original provider exception.
            throw new InvalidOperationException("Не удалось запустить Telegram-адаптер.");
        }
    }

    internal async Task HandleUpdateAsync(ITelegramBotClient client, Update update, CancellationToken token)
    {
        var message = update.Message;
        if (message?.Text is null || message.From is null || message.From.Id <= 0 || message.From.IsBot || message.Chat.Type != ChatType.Private)
            return;
        var actorId = message.From.Id;
        var chatId = message.Chat.Id;
        // Chat.Id is the reply destination, not the authenticated actor.
        // Telegram personal chats must correspond to the sender.
        if (chatId != actorId) return;
        logger.LogInformation("Обработка сообщения от пользователя {ChatId}", chatId);
        string response;
        try
        {
            using var scope = scopes.CreateScope();
            response = await scope.ServiceProvider.GetRequiredService<WorkoutCommandRouter>().ExecuteAsync(actorId, message.Text);
            logger.LogInformation("Обработка завершена. Код: {Code}", "OK");
        }
        catch (Exception e) when (e is UnauthorizedAccessException or KeyNotFoundException)
        {
            logger.LogInformation("Обработка завершена. Код: {Code}", "NOT_AVAILABLE");
            response = "Объект не найден или действие недоступно.";
        }
        catch (ArgumentException)
        {
            logger.LogInformation("Обработка завершена. Код: {Code}", "INVALID_INPUT");
            response = "Некорректные параметры. Проверьте /help и введённые значения.";
        }
        catch (InvalidOperationException e) when (e.Message is
            "У пользователя уже есть активная тренировочная сессия" or
            "Шаблон не содержит упражнений" or "Сессия уже завершена или прервана" or
            "Нельзя прервать неактивную сессию" or "Нельзя добавлять результаты подходов в неактивную сессию")
        {
            logger.LogInformation("Обработка завершена. Код: {Code}", "INVALID_STATE");
            response = "Операция недоступна в текущем состоянии. Проверьте /active и /sessions.";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception)
        {
            // A connection failure at commit may leave the outcome unknown. Never report success or certain rollback.
            logger.LogWarning("Обработка завершена. Код: {Code}", "UNCONFIRMED");
            response = "Не удалось подтвердить результат операции. Проверьте состояние перед повтором.";
        }
        try
        {
            // Plain text, no markup interpretation. Split below Telegram's maximum message length.
            for (var start = 0; start < response.Length;)
            {
                var length = Math.Min(3500, response.Length - start);
                if (start + length < response.Length && char.IsHighSurrogate(response[start + length - 1])) length--;
                await client.SendMessage(chatId: chatId, text: response.Substring(start, length), cancellationToken: token);
                start += length;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { logger.LogWarning("Не удалось отправить ответ. Код: {Code}", "SEND_FAILED"); }
    }

    internal Task HandleErrorAsync(ITelegramBotClient client, Exception exception, HandleErrorSource source, CancellationToken token)
    {
        if (exception is not OperationCanceledException)
            logger.LogWarning("Ошибка Telegram. Источник: {ErrorSource}", source);
        return Task.CompletedTask;
    }
}
