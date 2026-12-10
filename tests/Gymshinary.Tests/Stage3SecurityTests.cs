using Gymshinary.Bot.Configuration;
using Gymshinary.Bot.Domain.Entities;
using Gymshinary.Bot.Domain.Enums;
using Gymshinary.Bot.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Telegram.Bot.Requests;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Xunit;

namespace Gymshinary.Tests;

public sealed class Stage3SecurityTests
{
    private const long A = 1001, B = 1002, O = 9999;
    private static WorkoutService Service(IWorkoutRepository repo) => new(repo,
        Options.Create(new OperatorConfiguration { AllowedOperatorIds = [O] }));
    private static TemplateExercise Exercise(string name = "Жим", int sets = 3) => new()
    { ExerciseName = name, PlannedSets = sets, MinReps = 5, MaxReps = 8 };
    private static async Task<WorkoutTemplate> Setup(WorkoutService svc)
    {
        var p = await svc.CreateProgramAsync(A, "План");
        return await svc.CreateTemplateAsync(A, p.Id, "День A", [Exercise()]);
    }

    [Fact]
    public async Task SR01_SR04_OwnerEditsPlan_HistoryAndSnapshotsRemainIndependent()
    {
        var repo = new InMemoryWorkoutRepository();
        var svc = Service(repo);
        var t = await Setup(svc);
        var first = await svc.StartSessionAsync(A, t.Id);
        await svc.RecordSetAsync(A, first.Id, first.ExerciseSnapshots[0].Id, 80, 10);
        await svc.CompleteSessionAsync(A, first.Id);
        var interrupted = await svc.StartSessionAsync(A, t.Id);
        await svc.RecordSetAsync(A, interrupted.Id, interrupted.ExerciseSnapshots[0].Id, 90, 6);
        await svc.InterruptSessionAsync(O, interrupted.Id, "test");
        var active = await svc.StartSessionAsync(A, t.Id);
        await svc.RecordSetAsync(A, active.Id, active.ExerciseSnapshots[0].Id, 100, 4);
        var prev = await svc.GetPreviousResultAsync(A, "жим");
        Assert.Equal(first.Id, prev!.SessionId);
        Assert.Equal(80.0, Assert.Single(prev.Sets).Weight);
        Assert.Equal(2, (await svc.GetExerciseHistoryAsync(A, "Жим")).Count);
        Assert.Empty(await svc.GetExerciseHistoryAsync(B, "Жим"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.AddExerciseAsync(B, t.Id, Exercise("Чужое")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.EditExerciseAsync(B, t.Id, t.Exercises[0].Id, Exercise("Чужое")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.RemoveExerciseAsync(B, t.Id, t.Exercises[0].Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => svc.MoveExerciseAsync(B, t.Id, t.Exercises[0].Id, 1));
        Assert.Equal("Жим", Assert.Single((await svc.GetTemplateAsync(A,t.Id))!.Exercises).ExerciseName);
        await svc.RenameProgramAsync(A, t.ProgramId, "Новый план");
        await svc.RenameTemplateAsync(A,t.Id,"Новый день");
        await svc.EditExerciseAsync(A,t.Id,t.Exercises[0].Id,Exercise("Жим",5));
        var edited = await svc.AddExerciseAsync(A,t.Id,Exercise("Тяга"));
        await svc.MoveExerciseAsync(A,t.Id,edited.Exercises.Single(e=>e.ExerciseName=="Тяга").Id,1);
        foreach (var old in new[] { first, interrupted, active })
        {
            var saved = (await svc.GetSessionAsync(A,old.Id))!;
            var snapshot = Assert.Single(saved.ExerciseSnapshots);
            Assert.Equal(3, snapshot.PlannedSets);
            Assert.Equal("Жим", snapshot.ExerciseName);
            Assert.Single(saved.SetResults);
        }
        await svc.CompleteSessionAsync(A,active.Id);
        var fresh=await svc.StartSessionAsync(A,t.Id);
        Assert.Equal("Новый день",fresh.TemplateName);
        Assert.Equal("Тяга",fresh.ExerciseSnapshots[0].ExerciseName);
        Assert.Equal(5,fresh.ExerciseSnapshots[1].PlannedSets);
        await svc.RemoveExerciseAsync(A,t.Id,edited.Exercises.Single(e=>e.ExerciseName=="Тяга").Id);
        Assert.Equal(2,(await svc.GetSessionAsync(A,fresh.Id))!.ExerciseSnapshots.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task D02_RecordAndCloseRace_OnlySerializableOutcomes(bool interrupt)
    {
        var repo=new InMemoryWorkoutRepository(); var svc=Service(repo);
        var t=await Setup(svc); var s=await svc.StartSessionAsync(A,t.Id); var snapshot=s.ExerciseSnapshots[0].Id;
        var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var add=Task.Run(async()=> { await gate.Task; try { await svc.RecordSetAsync(A,s.Id,snapshot,80,5); return true; }
            catch(InvalidOperationException e) { Assert.Contains("неактивную сессию",e.Message); return false; } });
        var close=Task.Run(async()=> { await gate.Task; if(interrupt) await svc.InterruptSessionAsync(O,s.Id,"test"); else await svc.CompleteSessionAsync(A,s.Id); });
        gate.SetResult(); await Task.WhenAll(add,close);
        var final=(await svc.GetSessionAsync(A,s.Id))!;
        Assert.Equal(interrupt?SessionStatus.Interrupted:SessionStatus.Completed,final.Status);
        Assert.Equal(await add?1:0,final.SetResults.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>svc.RecordSetAsync(A,s.Id,snapshot,81,5));
        Assert.Equal(final.SetResults.Count,(await svc.GetSessionAsync(A,s.Id))!.SetResults.Count);
        // Force both serial orders, so a scheduling accident cannot hide either outcome.
        var addFirst=await svc.StartSessionAsync(A,t.Id);
        await svc.RecordSetAsync(A,addFirst.Id,addFirst.ExerciseSnapshots[0].Id,80,5);
        if(interrupt) await svc.InterruptSessionAsync(O,addFirst.Id,"test"); else await svc.CompleteSessionAsync(A,addFirst.Id);
        Assert.Single((await svc.GetSessionAsync(A,addFirst.Id))!.SetResults);
        var closeFirst=await svc.StartSessionAsync(A,t.Id);
        if(interrupt) await svc.InterruptSessionAsync(O,closeFirst.Id,"test"); else await svc.CompleteSessionAsync(A,closeFirst.Id);
        await Assert.ThrowsAsync<InvalidOperationException>(()=>svc.RecordSetAsync(A,closeFirst.Id,closeFirst.ExerciseSnapshots[0].Id,80,5));
        Assert.Empty((await svc.GetSessionAsync(A,closeFirst.Id))!.SetResults);
    }

    [Fact]
    public async Task SR05_TelegramCommandsEnforceIdentityAndPrivateChat()
    {
        var services=new ServiceCollection(); var repo=new InMemoryWorkoutRepository(); var svc=Service(repo);
        services.AddSingleton<IWorkoutService>(svc); services.AddSingleton<IOperatorWorkoutService>(svc);
        services.AddScoped<WorkoutCommandRouter>();
        using var provider=services.BuildServiceProvider();
        var bot=new TestTelegramBotClient(); var logger=new TestLogger<TelegramBotService>();
        var adapter=new TelegramBotService(bot,logger,provider.GetRequiredService<IServiceScopeFactory>());
        async Task<string> Send(long actor,string text,long? chat=null,ChatType type=ChatType.Private,bool hasSender=true)
        {
            bot.SentRequests.Clear();
            await adapter.HandleUpdateAsync(bot,new Update{Message=new Message{Id=1,Text=text,
                From=hasSender?new User{Id=actor,FirstName="Test"}:null,
                Chat=new Chat{Id=chat??actor,Type=type}}},CancellationToken.None);
            return string.Join("\n",bot.SentRequests.OfType<SendMessageRequest>().Select(r=>r.Text));
        }
        Assert.Contains("Программа",await Send(A,"/program PrivatePlan"));
        var p=Assert.Single(await svc.ListProgramsAsync(A));
        Assert.DoesNotContain("PrivatePlan",await Send(B,"/programs"));
        Assert.Contains("недоступно",await Send(B,$"/template {p.Id} | Foreign"));
        Assert.Contains("недоступно",await Send(B,$"/rename_program {p.Id} | Foreign"));
        Assert.Empty(await Send(B,"/program Spoof",chat:A));
        Assert.Empty(await Send(B,"/program Group",chat:-100, type:ChatType.Group));
        Assert.Empty(await Send(B,"/program NoSender",hasSender:false));
        Assert.Empty(await svc.ListProgramsAsync(B));
        await Send(A,$"/template {p.Id} | Day");
        var template=Assert.Single((await svc.GetProgramAsync(A,p.Id))!.Templates);
        await Send(A,$"/exercise {template.Id} | Press | 3 | 5 | 8");
        var begin=await Send(A,$"/begin {template.Id}");
        Assert.Contains("ID снимка",begin);
        var active=(await svc.GetActiveSessionAsync(A))!; var snap=active.ExerciseSnapshots[0].Id;
        Assert.Contains("записан",await Send(A,$"/set {active.Id} | {snap} | 10 | 80"));
        Assert.Contains("записан",await Send(A,$"/set {active.Id} | {snap} | 6"));
        Assert.Contains("недоступно",await Send(B,$"/status {active.Id}"));
        Assert.Contains("недоступно",await Send(B,$"/interrupt {active.Id} | {O}"));
        var tech=await Send(O,$"/status {active.Id}");
        Assert.DoesNotContain("Press",tech); Assert.DoesNotContain("80 кг",tech);
        Assert.Contains("активна",tech);
        Assert.Contains("завершена",await Send(A,$"/finish {active.Id}"));
        Assert.Contains("80 кг",await Send(A,"/history Press"));
        Assert.DoesNotContain("80 кг",await Send(B,"/history Press"));
        Assert.Contains("Предыдущий результат",await Send(A,$"/begin {template.Id}"));
        var second = (await svc.GetActiveSessionAsync(A))!;
        repo.FailOnOperatorLogSave = true;
        const string privateReason = "PRIVATE_REASON_TEST";
        Assert.Contains("Не удалось подтвердить",await Send(O,$"/interrupt {second.Id} | {privateReason}"));
        Assert.Equal(SessionStatus.Active,(await svc.GetSessionAsync(A,second.Id))!.Status);
        Assert.Empty(await repo.GetOperatorActionLogsBySessionIdAsync(second.Id));
        Assert.DoesNotContain(logger.Entries, x=>x.Contains(privateReason));
        Assert.DoesNotContain(logger.Entries, entry=>entry.Contains("PrivatePlan") || entry.Contains("80 кг"));
        Assert.Empty(logger.Exceptions);
    }
}
