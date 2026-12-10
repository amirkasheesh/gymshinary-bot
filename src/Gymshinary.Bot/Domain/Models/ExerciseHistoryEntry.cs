using Gymshinary.Bot.Domain.Entities;
using Gymshinary.Bot.Domain.Enums;

namespace Gymshinary.Bot.Domain.Models;

public sealed record ExerciseHistoryEntry(Guid SessionId, DateTime StartedAt, DateTime? EndedAt,
    SessionStatus Status, string ExerciseName, IReadOnlyList<ExerciseSetResult> Sets);
