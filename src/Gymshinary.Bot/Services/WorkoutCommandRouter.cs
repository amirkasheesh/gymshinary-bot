using System.Globalization;
using System.Text;
using Gymshinary.Bot.Domain.Entities;
using Gymshinary.Bot.Domain.Models;
using Gymshinary.Bot.Domain.Enums;

namespace Gymshinary.Bot.Services;

/// <summary>Routes only commands; actorId is established by the Telegram adapter, never by command arguments.</summary>
public sealed class WorkoutCommandRouter(IWorkoutService workout, IOperatorWorkoutService operators)
{
    public const string Help = """
        Доступные команды (разделитель параметров — |):
        /program Название
        /programs
        /rename_program ID | Название
        /template ID_программы | Название
        /show_template ID
        /rename_template ID | Название
        /exercise ID_шаблона | Название | подходы | мин_повторы | макс_повторы
        /edit_exercise ID_шаблона | ID_упражнения | Название | подходы | мин | макс
        /move_exercise ID_шаблона | ID_упражнения | позиция
        /remove_exercise ID_шаблона | ID_упражнения
        /begin ID_шаблона
        /active
        /session ID_сессии
        /set ID_сессии | ID_снимка | повторения [| вес]
        /finish ID_сессии
        /sessions
        /history Название упражнения
        /previous Название упражнения
        /status ID_сессии (оператор)
        /interrupt ID_сессии | причина (оператор)
        Скопируйте нужный ID из ответа бота. Вес можно не указывать после первого подхода упражнения. Десятичный разделитель — точка или запятая.
        """;

    public async Task<string> ExecuteAsync(long actorId, string text)
    {
        var trimmed = text.Trim();
        var space = trimmed.IndexOfAny(new[] { ' ', '\n', '\t', '\r' });
        var command = space < 0 ? trimmed : trimmed[..space];
        var args = space < 0 ? "" : trimmed[(space + 1)..].Trim();
        // Telegram may append @botname to commands; private chat only, actor is still supplied by adapter.
        command = command.Split('@')[0].ToLowerInvariant();
        string[] p;
        switch (command)
        {
            case "/start": NoArgs(args); return "Добро пожаловать в амбициозный проект по ведению дневника в тренажерке! /help — команды.";
            case "/help": NoArgs(args); return Help;
            case "/program":
                return ProgramText(await workout.CreateProgramAsync(actorId, One(args)));
            case "/programs":
                NoArgs(args); return NonEmpty((await workout.ListProgramsAsync(actorId)).Select(ProgramText), "У вас нет программ.");
            case "/rename_program":
                p = Parts(args, 2); return ProgramText(await workout.RenameProgramAsync(actorId, Id(p[0]), p[1]));
            case "/template":
                p = Parts(args, 2); return TemplateText(await workout.CreateTemplateAsync(actorId, Id(p[0]), p[1], []));
            case "/show_template":
                return TemplateText(await workout.GetTemplateAsync(actorId, Id(One(args))) ?? throw new KeyNotFoundException());
            case "/rename_template":
                p = Parts(args, 2); return TemplateText(await workout.RenameTemplateAsync(actorId, Id(p[0]), p[1]));
            case "/exercise":
                p = Parts(args, 5); return TemplateText(await workout.AddExerciseAsync(actorId, Id(p[0]), Exercise(p, 1)));
            case "/edit_exercise":
                p = Parts(args, 6); return TemplateText(await workout.EditExerciseAsync(actorId, Id(p[0]), Id(p[1]), Exercise(p, 2)));
            case "/move_exercise":
                p = Parts(args, 3); return TemplateText(await workout.MoveExerciseAsync(actorId, Id(p[0]), Id(p[1]), Number(p[2])));
            case "/remove_exercise":
                p = Parts(args, 2); return TemplateText(await workout.RemoveExerciseAsync(actorId, Id(p[0]), Id(p[1])));
            case "/begin":
                return await SessionText(actorId, await workout.StartSessionAsync(actorId, Id(One(args))));
            case "/active":
                NoArgs(args); var active = await workout.GetActiveSessionAsync(actorId);
                return active is null ? "Активной сессии нет." : await SessionText(actorId, active);
            case "/session":
                return await SessionText(actorId, await workout.GetSessionAsync(actorId, Id(One(args))) ?? throw new KeyNotFoundException());
            case "/set":
                p = Parts(args, 3, 4);
                var set = await workout.RecordSetAsync(actorId, Id(p[0]), Id(p[1]), p.Length == 4 ? Weight(p[3]) : null, Number(p[2]));
                return $"Подход {set.SetNumber} записан: {set.Weight.ToString(CultureInfo.InvariantCulture)} кг × {set.Reps}. /active — план и результаты.";
            case "/finish":
                var closed = await workout.CompleteSessionAsync(actorId, Id(One(args)));
                return $"Сессия {closed.Id} завершена. Записано подходов: {closed.SetResults.Count}.";
            case "/sessions":
                NoArgs(args); return NonEmpty((await workout.ListSessionsAsync(actorId)).OrderByDescending(s => s.StartedAt)
                    .Select(s => $"{s.StartedAt:u} | {Status(s.Status)} | {s.TemplateName}\n{s.Id}"), "История сессий пуста.");
            case "/history":
                return NonEmpty((await workout.GetExerciseHistoryAsync(actorId, One(args))).Select(HistoryText), "История упражнения пуста.");
            case "/previous":
                var previous = await workout.GetPreviousResultAsync(actorId, One(args));
                return previous is null ? "Нет предыдущего результата в завершённой сессии." : HistoryText(previous);
            case "/status":
                return TechnicalText(await operators.GetTechnicalStatusAsync(actorId, Id(One(args))));
            case "/interrupt":
                p = Parts(args, 2); return TechnicalText(await operators.InterruptSessionAsync(actorId, Id(p[0]), p[1]));
            default: return "Неизвестная команда. Воспользуйтесь /help, чтобы посмотреть список команд!";
        }
    }

    private static string One(string arg) => Parts(arg, 1)[0];
    private static void NoArgs(string arg) { if (arg.Length != 0) throw new ArgumentException(); }
    private static string[] Parts(string args, int min, int? max = null)
    {
        var values = args.Split('|', StringSplitOptions.TrimEntries);
        if (values.Length < min || values.Length > (max ?? min) || values.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException();
        return values;
    }
    private static Guid Id(string s) => Guid.TryParse(s, out var value) && value != Guid.Empty ? value : throw new ArgumentException();
    private static int Number(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : throw new ArgumentException();
    private static double Weight(string s) => double.TryParse(s.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n)
        && double.IsFinite(n) && n >= 0 ? n : throw new ArgumentException();
    private static TemplateExercise Exercise(string[] p, int i) => new()
    { ExerciseName = p[i], PlannedSets = Number(p[i+1]), MinReps = Number(p[i+2]), MaxReps = Number(p[i+3]) };
    private static string NonEmpty(IEnumerable<string> lines, string empty)
    { var result = string.Join("\n\n", lines); return result.Length == 0 ? empty : result; }
    private static string Status(SessionStatus s) => s switch
    {
        SessionStatus.Active => "активна", SessionStatus.Completed => "завершена", _ => "прервана"
    };
    private static string ProgramText(WorkoutProgram p) => $"Программа: {p.Name}\n{p.Id}\n" +
        NonEmpty(p.Templates.Select(t => $"Шаблон: {t.Name} — {t.Id}"), "Шаблонов пока нет.");
    private static string TemplateText(WorkoutTemplate t) => $"Шаблон: {t.Name}\n{t.Id}\n" + NonEmpty(
        t.Exercises.OrderBy(e=>e.OrderIndex).Select(e => $"{e.OrderIndex}. {e.ExerciseName} — {e.PlannedSets} × {e.MinReps}–{e.MaxReps}\n{e.Id}"), "Упражнений пока нет.");
    private static string SetsText(IEnumerable<ExerciseSetResult> sets) => NonEmpty(sets.Select(r =>
        $"{r.SetNumber}: {r.Weight.ToString(CultureInfo.InvariantCulture)} кг × {r.Reps}"), "Нет подходов.");
    private static string HistoryText(ExerciseHistoryEntry h) => $"{h.StartedAt:u} | {Status(h.Status)} | {h.ExerciseName}\n{SetsText(h.Sets)}";
    private static string TechnicalText(SessionTechnicalStatus s) => $"Сессия: {s.SessionId}\nСтатус: {Status(s.Status)}\nНачало: {s.StartedAt:u}\nОкончание: {s.EndedAt:u}";
    private async Task<string> SessionText(long actorId, WorkoutSession s)
    {
        var result = new StringBuilder($"{s.TemplateName} | {Status(s.Status)}\nID сессии: {s.Id}\n");
        foreach (var e in s.ExerciseSnapshots.OrderBy(e=>e.OrderIndex))
        {
            result.AppendLine($"\n{e.OrderIndex}. {e.ExerciseName} — {e.PlannedSets} × {e.MinReps}–{e.MaxReps}\nID снимка: {e.Id}");
            result.AppendLine(SetsText(s.SetResults.Where(r => r.ExerciseSnapshotId == e.Id).OrderBy(r=>r.SetNumber)));
            if (s.Status == SessionStatus.Active)
            {
                var previous = await workout.GetPreviousResultAsync(actorId, e.ExerciseName);
                result.AppendLine(previous is null ? "Предыдущий результат: нет" : "Предыдущий результат: " + HistoryText(previous));
            }
        }
        if (s.Status == SessionStatus.Active)
        {
            var next = s.ExerciseSnapshots.OrderBy(e=>e.OrderIndex).FirstOrDefault(e =>
                s.SetResults.Count(r => r.ExerciseSnapshotId == e.Id) < e.PlannedSets);
            if (next is not null)
            {
                var hasWeight = s.SetResults.Any(r => r.ExerciseSnapshotId == next.Id);
                result.AppendLine($"\nСледующий плановый подход: {next.ExerciseName}.");
                result.AppendLine($"/set {s.Id} | {next.Id} | ПОВТОРЕНИЯ" + (hasWeight ? "" : " | ВЕС"));
            }
            else result.AppendLine("Плановые подходы выполнены. Можно завершить сессию.");
        }
        return result.ToString();
    }
}
