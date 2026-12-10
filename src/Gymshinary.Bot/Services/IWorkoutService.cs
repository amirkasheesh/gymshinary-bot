using Gymshinary.Bot.Domain.Entities;
using Gymshinary.Bot.Domain.Models;

namespace Gymshinary.Bot.Services;

public interface IWorkoutService
{
    Task<WorkoutProgram> CreateProgramAsync(long userId, string name);
    Task<WorkoutTemplate> CreateTemplateAsync(long userId, Guid programId, string name, List<TemplateExercise> exercises);
    Task<WorkoutProgram?> GetProgramAsync(long userId, Guid programId);
    Task<WorkoutTemplate?> GetTemplateAsync(long userId, Guid templateId);

    Task<List<WorkoutProgram>> ListProgramsAsync(long userId);
    Task<WorkoutProgram> RenameProgramAsync(long userId, Guid programId, string name);
    Task<WorkoutTemplate> RenameTemplateAsync(long userId, Guid templateId, string name);
    Task<WorkoutTemplate> AddExerciseAsync(long userId, Guid templateId, TemplateExercise exercise);
    Task<WorkoutTemplate> EditExerciseAsync(long userId, Guid templateId, Guid exerciseId, TemplateExercise exercise);
    Task<WorkoutTemplate> MoveExerciseAsync(long userId, Guid templateId, Guid exerciseId, int position);
    Task<WorkoutTemplate> RemoveExerciseAsync(long userId, Guid templateId, Guid exerciseId);
    Task<WorkoutSession?> GetActiveSessionAsync(long userId);
    Task<List<WorkoutSession>> ListSessionsAsync(long userId);
    Task<List<ExerciseHistoryEntry>> GetExerciseHistoryAsync(long userId, string name);
    Task<ExerciseHistoryEntry?> GetPreviousResultAsync(long userId, string name);

    Task<WorkoutSession> StartSessionAsync(long userId, Guid templateId);
    Task<WorkoutSession?> GetSessionAsync(long userId, Guid sessionId);
    Task<ExerciseSetResult> RecordSetAsync(long userId, Guid sessionId, Guid exerciseSnapshotId, double? weight, int reps);
    Task<WorkoutSession> CompleteSessionAsync(long userId, Guid sessionId);
}
