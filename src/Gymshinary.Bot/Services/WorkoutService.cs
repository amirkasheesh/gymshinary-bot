using Gymshinary.Bot.Configuration;
using Gymshinary.Bot.Domain.Entities;
using Gymshinary.Bot.Domain.Models;
using Gymshinary.Bot.Domain.Enums;
using Microsoft.Extensions.Options;

namespace Gymshinary.Bot.Services;

public class WorkoutService : IWorkoutService, IOperatorWorkoutService
{
    private readonly IWorkoutRepository _repository;
    private readonly OperatorConfiguration _operatorConfig;

    public WorkoutService(IWorkoutRepository repository, IOptions<OperatorConfiguration> operatorOptions)
    {
        _repository = repository;
        _operatorConfig = operatorOptions.Value;
    }

    public async Task<WorkoutProgram> CreateProgramAsync(long userId, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Название программы не может быть пустым", nameof(name));
        }

        var program = new WorkoutProgram
        {
            UserId = userId,
            Name = ValidName(name)
        };

        await _repository.SaveProgramAsync(program);
        return program;
    }

    public async Task<WorkoutTemplate> CreateTemplateAsync(long userId, Guid programId, string name, List<TemplateExercise> exercises)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Название шаблона не может быть пустым", nameof(name));
        }

        var program = await _repository.GetProgramByIdAsync(programId);
        if (program == null || program.UserId != userId)
        {
            throw new UnauthorizedAccessException("Нет доступа к указанной программе или программа не найдена");
        }

        var template = new WorkoutTemplate(programId, userId, ValidName(name), exercises.Select((e, i) => ValidExercise(e, i + 1, Guid.NewGuid(), Guid.Empty)));

        await _repository.SaveTemplateAsync(template);
        return template;
    }

    public async Task<WorkoutProgram?> GetProgramAsync(long userId, Guid programId)
    {
        var program = await _repository.GetProgramByIdAsync(programId);
        if (program == null || program.UserId != userId)
        {
            return null;
        }

        return program;
    }

    public async Task<WorkoutTemplate?> GetTemplateAsync(long userId, Guid templateId)
    {
        var template = await _repository.GetTemplateByIdAsync(templateId);
        if (template == null || template.UserId != userId)
        {
            return null;
        }

        return template;
    }

    private static string ValidName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 120)
            throw new ArgumentException("Название должно содержать от 1 до 120 символов");
        return name.Trim();
    }

    private static TemplateExercise ValidExercise(TemplateExercise exercise, int order, Guid id, Guid templateId)
    {
        if (exercise.PlannedSets <= 0 || exercise.MinReps <= 0 || exercise.MaxReps < exercise.MinReps)
            throw new ArgumentException("Некорректные параметры упражнения");
        return new TemplateExercise { Id = id, TemplateId = templateId, OrderIndex = order,
            ExerciseName = ValidName(exercise.ExerciseName), PlannedSets = exercise.PlannedSets,
            MinReps = exercise.MinReps, MaxReps = exercise.MaxReps };
    }

    private static void RequireOwner(long actual, long requested)
    {
        if (actual != requested) throw new UnauthorizedAccessException();
    }

    public Task<List<WorkoutProgram>> ListProgramsAsync(long userId) => _repository.GetProgramsByUserIdAsync(userId);

    public Task<WorkoutProgram> RenameProgramAsync(long userId, Guid programId, string name) =>
        _repository.UpdateProgramAtomicAsync(programId, p => { RequireOwner(p.UserId, userId); p.Name = ValidName(name); });

    public Task<WorkoutTemplate> RenameTemplateAsync(long userId, Guid templateId, string name) =>
        _repository.UpdateTemplateAtomicAsync(templateId, t => { RequireOwner(t.UserId, userId); t.Name = ValidName(name); });

    public Task<WorkoutTemplate> AddExerciseAsync(long userId, Guid templateId, TemplateExercise exercise) =>
        _repository.UpdateTemplateAtomicAsync(templateId, t =>
        {
            RequireOwner(t.UserId, userId);
            var next = t.Exercises.Count == 0 ? 1 : checked(t.Exercises.Max(e => e.OrderIndex) + 1);
            t.AddExercise(ValidExercise(exercise, next, Guid.NewGuid(), t.Id));
        });

    public Task<WorkoutTemplate> EditExerciseAsync(long userId, Guid templateId, Guid exerciseId, TemplateExercise exercise) =>
        _repository.UpdateTemplateAtomicAsync(templateId, t =>
        {
            RequireOwner(t.UserId, userId);
            var old = t.Exercises.SingleOrDefault(e => e.Id == exerciseId) ?? throw new KeyNotFoundException();
            t.ReplaceExercises(t.Exercises.Select(e => e.Id == exerciseId ? ValidExercise(exercise, old.OrderIndex, old.Id, t.Id) : e));
        });

    public Task<WorkoutTemplate> MoveExerciseAsync(long userId, Guid templateId, Guid exerciseId, int position) =>
        _repository.UpdateTemplateAtomicAsync(templateId, t =>
        {
            RequireOwner(t.UserId, userId);
            var items = t.Exercises.OrderBy(e => e.OrderIndex).ToList();
            var item = items.SingleOrDefault(e => e.Id == exerciseId) ?? throw new KeyNotFoundException();
            if (position < 1 || position > items.Count) throw new ArgumentException();
            items.Remove(item); items.Insert(position - 1, item);
            t.ReplaceExercises(items.Select((e, i) => ValidExercise(e, i + 1, e.Id, t.Id)));
        });

    public Task<WorkoutTemplate> RemoveExerciseAsync(long userId, Guid templateId, Guid exerciseId) =>
        _repository.UpdateTemplateAtomicAsync(templateId, t =>
        {
            RequireOwner(t.UserId, userId);
            if (!t.Exercises.Any(e => e.Id == exerciseId)) throw new KeyNotFoundException();
            t.ReplaceExercises(t.Exercises.Where(e => e.Id != exerciseId));
        });

    public Task<WorkoutSession?> GetActiveSessionAsync(long userId) => _repository.GetActiveSessionByUserIdAsync(userId);
    public Task<List<WorkoutSession>> ListSessionsAsync(long userId) => _repository.GetSessionsByUserIdAsync(userId);

    public async Task<List<ExerciseHistoryEntry>> GetExerciseHistoryAsync(long userId, string name)
    {
        name = ValidName(name);
        var sessions = await _repository.GetSessionsByUserIdAsync(userId);
        return sessions.Where(s => s.Status != SessionStatus.Active)
            .OrderByDescending(s => s.EndedAt).ThenByDescending(s => s.StartedAt).ThenBy(s => s.Id)
            .SelectMany(s => s.ExerciseSnapshots.Where(e => string.Equals(e.ExerciseName.Trim(), name, StringComparison.OrdinalIgnoreCase))
                .Select(e => new ExerciseHistoryEntry(s.Id, s.StartedAt, s.EndedAt, s.Status, e.ExerciseName,
                    s.SetResults.Where(r => r.ExerciseSnapshotId == e.Id).OrderBy(r => r.SetNumber).ToList())))
            .Where(e => e.Sets.Count > 0).ToList();
    }

    public async Task<ExerciseHistoryEntry?> GetPreviousResultAsync(long userId, string name) =>
        (await GetExerciseHistoryAsync(userId, name)).FirstOrDefault(e => e.Status == SessionStatus.Completed);

    public async Task<WorkoutSession> StartSessionAsync(long userId, Guid templateId)
    {
        var template = await _repository.GetTemplateByIdAsync(templateId);
        if (template == null || template.UserId != userId)
        {
            throw new UnauthorizedAccessException("Нет доступа к указанному шаблону или шаблон не найден");
        }

        var session = new WorkoutSession(userId, template.Id, template.Name);

        return await _repository.CreateSessionIfNoActiveAsync(session);
    }

    public async Task<WorkoutSession?> GetSessionAsync(long userId, Guid sessionId)
    {
        var session = await _repository.GetSessionByIdAsync(sessionId);
        if (session == null || session.UserId != userId)
        {
            return null;
        }

        return session;
    }

    public async Task<ExerciseSetResult> RecordSetAsync(long userId, Guid sessionId, Guid exerciseSnapshotId, double? weight, int reps)
    {
        if (reps <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(reps), "Количество повторений должно быть положительным числом");
        }

        if (weight.HasValue && (!double.IsFinite(weight.Value) || weight.Value < 0))
        {
            throw new ArgumentOutOfRangeException(nameof(weight), "Рабочий вес должен быть неотрицательным конечным числом");
        }

        ExerciseSetResult? createdResult = null;

        await _repository.UpdateSessionAtomicAsync(sessionId, session =>
        {
            if (session.UserId != userId)
            {
                throw new UnauthorizedAccessException("Нет доступа к указанной сессии или сессия не найдена");
            }

            if (session.Status != SessionStatus.Active)
                throw new InvalidOperationException("Нельзя добавлять результаты подходов в неактивную сессию");

            var snapshot = session.ExerciseSnapshots.FirstOrDefault(s => s.Id == exerciseSnapshotId);
            if (snapshot == null)
            {
                throw new ArgumentException("Упражнение не найдено в плане текущей сессии", nameof(exerciseSnapshotId));
            }

            double finalWeight;
            if (weight.HasValue)
            {
                finalWeight = weight.Value;
            }
            else
            {
                var previousSet = session.SetResults
                    .Where(r => r.ExerciseSnapshotId == exerciseSnapshotId)
                    .OrderByDescending(r => r.SetNumber)
                    .FirstOrDefault();

                if (previousSet == null)
                {
                    throw new ArgumentException("Для первого подхода необходимо указать рабочий вес", nameof(weight));
                }

                finalWeight = previousSet.Weight;
            }

            var setNumber = session.SetResults.Count(r => r.ExerciseSnapshotId == exerciseSnapshotId) + 1;

            createdResult = new ExerciseSetResult
            {
                SessionId = session.Id,
                ExerciseSnapshotId = exerciseSnapshotId,
                SetNumber = setNumber,
                Weight = finalWeight,
                Reps = reps,
                RecordedAt = DateTime.UtcNow
            };

            session.AddSetResult(createdResult);
        });

        return createdResult!;
    }

    public async Task<WorkoutSession> CompleteSessionAsync(long userId, Guid sessionId)
    {
        return await _repository.UpdateSessionAtomicAsync(sessionId, session =>
        {
            if (session.UserId != userId)
            {
                throw new UnauthorizedAccessException("Нет доступа к указанной сессии или сессия не найдена");
            }

            session.Complete();
        });
    }

    public async Task<SessionTechnicalStatus> GetTechnicalStatusAsync(long operatorId, Guid sessionId)
    {
        if (!_operatorConfig.AllowedOperatorIds.Contains(operatorId))
        {
            throw new UnauthorizedAccessException("Пользователь не обладает полномочиями технического оператора");
        }

        var session = await _repository.GetSessionByIdAsync(sessionId);
        if (session == null)
        {
            throw new KeyNotFoundException("Сессия не найдена");
        }

        return new SessionTechnicalStatus
        {
            SessionId = session.Id,
            Status = session.Status,
            StartedAt = session.StartedAt,
            EndedAt = session.EndedAt
        };
    }

    public async Task<SessionTechnicalStatus> InterruptSessionAsync(long operatorId, Guid sessionId, string reason)
    {
        if (!_operatorConfig.AllowedOperatorIds.Contains(operatorId))
        {
            throw new UnauthorizedAccessException("Пользователь не обладает полномочиями технического оператора");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ArgumentException("Причина служебного прерывания не может быть пустой", nameof(reason));
        }

        var (session, _) = await _repository.InterruptSessionAtomicAsync(sessionId, operatorId, reason);

        return new SessionTechnicalStatus
        {
            SessionId = session.Id,
            Status = session.Status,
            StartedAt = session.StartedAt,
            EndedAt = session.EndedAt
        };
    }
}
