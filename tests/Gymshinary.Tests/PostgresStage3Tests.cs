using Gymshinary.Bot.Configuration;
using Gymshinary.Bot.Domain.Entities;
using Gymshinary.Bot.Domain.Enums;
using Gymshinary.Bot.Services;
using Microsoft.Extensions.Options;
using Npgsql;
using Xunit;

namespace Gymshinary.Tests;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GYMSHINARY_TEST_DB")))
            Skip = "Set GYMSHINARY_TEST_DB to a dedicated local test database.";
    }
}

public sealed class PostgresStage3Tests
{
    [PostgresFact]
    public async Task PersistentRepository_Authorization_Snapshot_Race_AuditRollback_AndParameterizedInput()
    {
        var raw=Environment.GetEnvironmentVariable("GYMSHINARY_TEST_DB")!;
        var schema="gym_test_"+Guid.NewGuid().ToString("N"); // generated identifier, not user input
        await using var admin=NpgsqlDataSource.Create(raw);
        async Task Ddl(NpgsqlDataSource source,string sql)
        { await using var cmd=source.CreateCommand(sql); await cmd.ExecuteNonQueryAsync(); }
        await Ddl(admin,$"CREATE SCHEMA {schema}");
        try
        {
            var cs=new NpgsqlConnectionStringBuilder(raw){SearchPath=schema}.ConnectionString;
            await using var source=NpgsqlDataSource.Create(cs);
            var repo=new PostgresWorkoutRepository(source); await repo.InitializeAsync();
            var opts=Options.Create(new OperatorConfiguration{AllowedOperatorIds=[9999]});
            var svc=new WorkoutService(repo,opts);
            var literal="O'Brien'; DROP TABLE gym_programs; --";
            var p=await svc.CreateProgramAsync(1001,literal);
            var other=await svc.CreateProgramAsync(1002,"Other user's program");
            Assert.Single(await svc.ListProgramsAsync(1001));
            Assert.Null(await svc.GetProgramAsync(1001,other.Id));
            var t=await svc.CreateTemplateAsync(1001,p.Id,"Day",[new TemplateExercise{ExerciseName="Press",PlannedSets=3,MinReps=5,MaxReps=8}]);
            await Ddl(source,"ALTER TABLE gym_templates ADD CONSTRAINT test_template_failure CHECK (exercises::text NOT LIKE '%FAIL_TEMPLATE%')");
            await Assert.ThrowsAsync<PostgresException>(()=>svc.AddExerciseAsync(1001,t.Id,new TemplateExercise
                {ExerciseName="FAIL_TEMPLATE",PlannedSets=2,MinReps=5,MaxReps=8}));
            Assert.Equal("Press",Assert.Single((await svc.GetTemplateAsync(1001,t.Id))!.Exercises).ExerciseName);
            Assert.Equal(literal,(await svc.GetProgramAsync(1001,p.Id))!.Name);
            var s=await svc.StartSessionAsync(1001,t.Id);
            var snap=s.ExerciseSnapshots[0].Id;
            Assert.Null(await svc.GetProgramAsync(1002,p.Id));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>svc.RecordSetAsync(1002,s.Id,snap,50,5));
            await svc.RecordSetAsync(1001,s.Id,snap,80,5);
            await svc.EditExerciseAsync(1001,t.Id,t.Exercises[0].Id,new TemplateExercise{ExerciseName="Press",PlannedSets=5,MinReps=5,MaxReps=8});
            // Fail the real INSERT into the audit table, after the session UPDATE, in the same DB transaction.
            await Ddl(source,"ALTER TABLE gym_operator_logs ADD CONSTRAINT test_audit_failure CHECK (reason <> 'FAIL_AUDIT')");
            await Assert.ThrowsAsync<PostgresException>(()=>svc.InterruptSessionAsync(9999,s.Id,"FAIL_AUDIT"));
            var after=(await svc.GetSessionAsync(1001,s.Id))!;
            Assert.Equal(SessionStatus.Active,after.Status); Assert.Single(after.SetResults);
            Assert.Empty(await repo.GetOperatorActionLogsBySessionIdAsync(s.Id));
            // New DataSource = new connection pool and repository instance (no shared in-memory state).
            await using var source2=NpgsqlDataSource.Create(cs);
            var repo2=new PostgresWorkoutRepository(source2);
            var svc2=new WorkoutService(repo2,opts);
            Assert.Equal(literal,(await svc2.GetProgramAsync(1001,p.Id))!.Name);
            Assert.Equal(3,(await svc2.GetSessionAsync(1001,s.Id))!.ExerciseSnapshots[0].PlannedSets);
            var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var add=Task.Run(async()=> { await gate.Task; try { await svc.RecordSetAsync(1001,s.Id,snap,null,6); return true; }
                catch(InvalidOperationException e){ Assert.Contains("неактивную сессию",e.Message); return false; } });
            var close=Task.Run(async()=> { await gate.Task; await svc2.CompleteSessionAsync(1001,s.Id); });
            gate.SetResult(); await Task.WhenAll(add,close);
            var saved=(await svc2.GetSessionAsync(1001,s.Id))!;
            Assert.Equal(SessionStatus.Completed,saved.Status); Assert.Equal(await add?2:1,saved.SetResults.Count);
            Assert.Equal(s.Id,(await svc2.GetPreviousResultAsync(1001,"Press"))!.SessionId);
            var next=await svc2.StartSessionAsync(1001,t.Id); Assert.Equal(5,next.ExerciseSnapshots[0].PlannedSets);
            await svc2.InterruptSessionAsync(9999,next.Id,literal);
            Assert.Equal(literal,Assert.Single(await repo2.GetOperatorActionLogsBySessionIdAsync(next.Id)).Reason);
            Assert.Equal("Other user's program",(await svc2.GetProgramAsync(1002,other.Id))!.Name);
        }
        finally { await Ddl(admin,$"DROP SCHEMA {schema} CASCADE"); }
    }
}
