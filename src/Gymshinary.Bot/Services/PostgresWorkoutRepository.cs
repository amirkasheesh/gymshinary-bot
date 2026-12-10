using System.Text.Json;
using Gymshinary.Bot.Domain.Entities;
using Gymshinary.Bot.Domain.Enums;
using Npgsql;

namespace Gymshinary.Bot.Services;

// A deliberately coarse transaction lock: one database, one application namespace.
// Every repository operation participates, including reads spanning multiple tables.
public sealed class PostgresWorkoutRepository(NpgsqlDataSource dataSource) : IWorkoutRepository
{
    private const long LockKey = 73841902651017L;

    private async Task<T> Transaction<T>(Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> action)
    {
        await using var connection = await dataSource.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        await Execute(connection, transaction, "SELECT pg_advisory_xact_lock(@key)", ("key", LockKey));
        var result = await action(connection, transaction);
        await transaction.CommitAsync();
        return result;
    }

    private static NpgsqlCommand Command(NpgsqlConnection c, NpgsqlTransaction t, string sql,
        params (string Name, object Value)[] parameters)
    {
        var cmd = new NpgsqlCommand(sql, c, t);
        foreach (var (name, value) in parameters) cmd.Parameters.AddWithValue(name, value);
        return cmd;
    }

    private static async Task Execute(NpgsqlConnection c, NpgsqlTransaction t, string sql,
        params (string Name, object Value)[] parameters)
    {
        await using var cmd = Command(c, t, sql, parameters);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<List<T>> Query<T>(NpgsqlConnection c, NpgsqlTransaction t, string sql,
        Func<NpgsqlDataReader, T> read, params (string Name, object Value)[] parameters)
    {
        await using var cmd = Command(c, t, sql, parameters);
        await using var reader = await cmd.ExecuteReaderAsync();
        var rows = new List<T>();
        while (await reader.ReadAsync()) rows.Add(read(reader));
        return rows;
    }

    public Task InitializeAsync() => Transaction(async (c, t) =>
    {
        // Version 1. Future schema changes must use explicit migrations, not destructive startup DDL.
        await Execute(c, t, """
            CREATE TABLE IF NOT EXISTS gym_schema_version (version integer PRIMARY KEY CHECK (version = 1));
            INSERT INTO gym_schema_version VALUES (1) ON CONFLICT DO NOTHING;
            CREATE TABLE IF NOT EXISTS gym_programs (
                id uuid PRIMARY KEY, user_id bigint NOT NULL, name text NOT NULL,
                created_at timestamptz NOT NULL, UNIQUE (id, user_id));
            CREATE TABLE IF NOT EXISTS gym_templates (
                id uuid PRIMARY KEY, program_id uuid NOT NULL, user_id bigint NOT NULL,
                name text NOT NULL, exercises jsonb NOT NULL,
                UNIQUE (id, user_id), FOREIGN KEY (program_id, user_id) REFERENCES gym_programs(id, user_id));
            CREATE TABLE IF NOT EXISTS gym_sessions (
                id uuid PRIMARY KEY, user_id bigint NOT NULL, template_id uuid NOT NULL,
                template_name text NOT NULL, status integer NOT NULL CHECK (status IN (1,2,3)),
                started_at timestamptz NOT NULL, ended_at timestamptz,
                snapshots jsonb NOT NULL, results jsonb NOT NULL,
                CHECK ((status = 1 AND ended_at IS NULL) OR (status <> 1 AND ended_at IS NOT NULL)),
                FOREIGN KEY (template_id, user_id) REFERENCES gym_templates(id, user_id));
            CREATE UNIQUE INDEX IF NOT EXISTS gym_one_active_session ON gym_sessions(user_id) WHERE status = 1;
            CREATE INDEX IF NOT EXISTS gym_session_history ON gym_sessions(user_id, started_at);
            CREATE TABLE IF NOT EXISTS gym_operator_logs (
                id uuid PRIMARY KEY, session_id uuid NOT NULL UNIQUE REFERENCES gym_sessions(id),
                operator_id bigint NOT NULL, reason text NOT NULL CHECK (length(trim(reason)) > 0),
                recorded_at timestamptz NOT NULL);
            """);
        return true;
    });

    private static WorkoutProgram ReadProgram(NpgsqlDataReader r) => new()
    { Id = r.GetGuid(0), UserId = r.GetInt64(1), Name = r.GetString(2), CreatedAt = r.GetDateTime(3) };
    private static WorkoutTemplate ReadTemplate(NpgsqlDataReader r) => WorkoutTemplate.Restore(
        r.GetGuid(0), r.GetGuid(1), r.GetInt64(2), r.GetString(3),
        JsonSerializer.Deserialize<List<TemplateExercise>>(r.GetString(4))!);
    private static WorkoutSession ReadSession(NpgsqlDataReader r) => WorkoutSession.Restore(
        r.GetGuid(0), r.GetInt64(1), r.GetGuid(2), r.GetString(3), (SessionStatus)r.GetInt32(4),
        r.GetDateTime(5), r.IsDBNull(6) ? null : r.GetDateTime(6),
        JsonSerializer.Deserialize<List<SessionExerciseSnapshot>>(r.GetString(7))!,
        JsonSerializer.Deserialize<List<ExerciseSetResult>>(r.GetString(8))!);

    private const string Programs = "SELECT id,user_id,name,created_at FROM gym_programs";
    private const string Templates = "SELECT id,program_id,user_id,name,exercises FROM gym_templates";
    private const string Sessions = "SELECT id,user_id,template_id,template_name,status,started_at,ended_at,snapshots,results FROM gym_sessions";

    private static async Task<List<WorkoutProgram>> WithTemplates(NpgsqlConnection c, NpgsqlTransaction t,
        List<WorkoutProgram> programs)
    {
        var result = new List<WorkoutProgram>();
        foreach (var p in programs)
            result.Add(p.CopyWithTemplates(await Query(c, t, Templates + " WHERE program_id=@id ORDER BY id", ReadTemplate, ("id", p.Id))));
        return result;
    }

    private static Task WriteTemplate(NpgsqlConnection c, NpgsqlTransaction t, WorkoutTemplate x) => Execute(c, t,
        """
        INSERT INTO gym_templates(id,program_id,user_id,name,exercises) VALUES (@id,@parent,@owner,@name,CAST(@items AS jsonb))
        ON CONFLICT (id) DO UPDATE SET name=EXCLUDED.name,exercises=EXCLUDED.exercises
        """, ("id",x.Id),("parent",x.ProgramId),("owner",x.UserId),("name",x.Name),("items",JsonSerializer.Serialize(x.Exercises)));

    private static async Task WriteSession(NpgsqlConnection c, NpgsqlTransaction t, WorkoutSession x)
    {
        // Use an explicitly typed nullable timestamp, because AddWithValue cannot infer DBNull's type.
        await using var cmd = Command(c,t,"""
            INSERT INTO gym_sessions(id,user_id,template_id,template_name,status,started_at,ended_at,snapshots,results)
            VALUES (@id,@owner,@template,@name,@status,@started,@ended,CAST(@snapshots AS jsonb),CAST(@results AS jsonb))
            ON CONFLICT(id) DO UPDATE SET status=EXCLUDED.status,ended_at=EXCLUDED.ended_at,results=EXCLUDED.results
            """,("id",x.Id),("owner",x.UserId),("template",x.TemplateId),("name",x.TemplateName),
            ("status",(int)x.Status),("started",x.StartedAt),("snapshots",JsonSerializer.Serialize(x.ExerciseSnapshots)),
            ("results",JsonSerializer.Serialize(x.SetResults)));
        cmd.Parameters.Add("ended", NpgsqlTypes.NpgsqlDbType.TimestampTz).Value = (object?)x.EndedAt ?? DBNull.Value;
        await cmd.ExecuteNonQueryAsync();
    }

    public Task SaveProgramAsync(WorkoutProgram program) => Transaction(async (c,t) =>
    {
        await Execute(c,t,"""
            INSERT INTO gym_programs(id,user_id,name,created_at) VALUES(@id,@owner,@name,@created)
            ON CONFLICT(id) DO UPDATE SET name=EXCLUDED.name
            """,("id",program.Id),("owner",program.UserId),("name",program.Name),("created",program.CreatedAt));
        foreach (var template in program.Templates)
        {
            if (template.ProgramId != program.Id || template.UserId != program.UserId) throw new InvalidOperationException();
            await Execute(c,t,"""
                INSERT INTO gym_templates(id,program_id,user_id,name,exercises) VALUES(@id,@parent,@owner,@name,CAST(@items AS jsonb))
                ON CONFLICT(id) DO NOTHING
                """,("id",template.Id),("parent",program.Id),("owner",program.UserId),("name",template.Name),
                ("items",JsonSerializer.Serialize(template.Exercises)));
        }
        return true;
    });
    public Task<WorkoutProgram?> GetProgramByIdAsync(Guid programId) => Transaction(async(c,t) =>
        (await WithTemplates(c,t,await Query(c,t,Programs+" WHERE id=@id",ReadProgram,("id",programId)))).SingleOrDefault());
    public Task<List<WorkoutProgram>> GetProgramsByUserIdAsync(long userId) => Transaction(async(c,t) =>
        await WithTemplates(c,t,await Query(c,t,Programs+" WHERE user_id=@owner ORDER BY created_at,id",ReadProgram,("owner",userId))));
    public Task<WorkoutProgram> UpdateProgramAtomicAsync(Guid programId, Action<WorkoutProgram> change) => Transaction(async(c,t) =>
    {
        var p=(await WithTemplates(c,t,await Query(c,t,Programs+" WHERE id=@id",ReadProgram,("id",programId)))).SingleOrDefault() ?? throw new KeyNotFoundException();
        change(p);
        await Execute(c,t,"UPDATE gym_programs SET name=@name WHERE id=@id",("name",p.Name),("id",p.Id));
        return p;
    });
    public Task SaveTemplateAsync(WorkoutTemplate template) => Transaction(async(c,t) => { await WriteTemplate(c,t,template); return true; });
    public Task<WorkoutTemplate?> GetTemplateByIdAsync(Guid templateId) => Transaction(async(c,t) =>
        (await Query(c,t,Templates+" WHERE id=@id",ReadTemplate,("id",templateId))).SingleOrDefault());
    public Task<List<WorkoutTemplate>> GetTemplatesByProgramIdAsync(Guid programId) => Transaction((c,t) =>
        Query(c,t,Templates+" WHERE program_id=@id ORDER BY id",ReadTemplate,("id",programId)));
    public Task<WorkoutTemplate> UpdateTemplateAtomicAsync(Guid templateId, Action<WorkoutTemplate> change) => Transaction(async(c,t) =>
    {
        var x=(await Query(c,t,Templates+" WHERE id=@id",ReadTemplate,("id",templateId))).SingleOrDefault() ?? throw new KeyNotFoundException();
        change(x); await WriteTemplate(c,t,x); return x;
    });
    public Task<WorkoutSession> CreateSessionIfNoActiveAsync(WorkoutSession session) => Transaction(async(c,t) =>
    {
        if ((await Query(c,t,Sessions+" WHERE user_id=@owner AND status=1",ReadSession,("owner",session.UserId))).Count != 0)
            throw new InvalidOperationException("У пользователя уже есть активная тренировочная сессия");
        // Re-read template under the same transaction lock. Snapshot corresponds to one committed revision.
        var template=(await Query(c,t,Templates+" WHERE id=@id",ReadTemplate,("id",session.TemplateId))).SingleOrDefault();
        if (template is null || template.UserId != session.UserId) throw new UnauthorizedAccessException();
        if (template.Exercises.Count == 0) throw new InvalidOperationException("Шаблон не содержит упражнений");
        var current=new WorkoutSession(session.UserId,template.Id,template.Name){Id=session.Id};
        foreach (var e in template.Exercises.OrderBy(e=>e.OrderIndex)) current.AddExerciseSnapshot(new SessionExerciseSnapshot
        {SessionId=current.Id,ExerciseId=e.Id,ExerciseName=e.ExerciseName,OrderIndex=e.OrderIndex,PlannedSets=e.PlannedSets,MinReps=e.MinReps,MaxReps=e.MaxReps});
        await WriteSession(c,t,current); return current;
    });
    public Task<WorkoutSession?> GetSessionByIdAsync(Guid sessionId) => Transaction(async(c,t) =>
        (await Query(c,t,Sessions+" WHERE id=@id",ReadSession,("id",sessionId))).SingleOrDefault());
    public Task<WorkoutSession?> GetActiveSessionByUserIdAsync(long userId) => Transaction(async(c,t) =>
        (await Query(c,t,Sessions+" WHERE user_id=@owner AND status=1",ReadSession,("owner",userId))).SingleOrDefault());
    public Task<List<WorkoutSession>> GetSessionsByUserIdAsync(long userId) => Transaction((c,t) =>
        Query(c,t,Sessions+" WHERE user_id=@owner ORDER BY started_at DESC,id",ReadSession,("owner",userId)));
    private static async Task<WorkoutSession> RequiredSession(NpgsqlConnection c,NpgsqlTransaction t,Guid id) =>
        (await Query(c,t,Sessions+" WHERE id=@id",ReadSession,("id",id))).SingleOrDefault() ?? throw new KeyNotFoundException();
    public Task<WorkoutSession> UpdateSessionAtomicAsync(Guid sessionId, Action<WorkoutSession> updateAction) => Transaction(async(c,t) =>
    { var x=await RequiredSession(c,t,sessionId); updateAction(x); await WriteSession(c,t,x); return x; });
    public Task<(WorkoutSession Session, OperatorActionLog Log)> InterruptSessionAtomicAsync(Guid sessionId,long operatorId,string reason) => Transaction(async(c,t) =>
    {
        var x=await RequiredSession(c,t,sessionId); x.Interrupt();
        var log=new OperatorActionLog{SessionId=sessionId,OperatorId=operatorId,Reason=reason.Trim()};
        await WriteSession(c,t,x);
        await Execute(c,t,"INSERT INTO gym_operator_logs(id,session_id,operator_id,reason,recorded_at) VALUES(@id,@session,@actor,@reason,@time)",
            ("id",log.Id),("session",sessionId),("actor",operatorId),("reason",log.Reason),("time",log.Timestamp));
        return (x,log);
    });
    public Task<List<OperatorActionLog>> GetOperatorActionLogsBySessionIdAsync(Guid sessionId) => Transaction((c,t) => Query(c,t,
        "SELECT id,session_id,operator_id,reason,recorded_at FROM gym_operator_logs WHERE session_id=@id", r=>new OperatorActionLog
        {Id=r.GetGuid(0),SessionId=r.GetGuid(1),OperatorId=r.GetInt64(2),Reason=r.GetString(3),Timestamp=r.GetDateTime(4)},("id",sessionId)));
}
