using NyxWeave.Core;
using NyxWeave.Storage;
using NyxWeave.Tests.Support;

namespace NyxWeave.Tests;

public class LocalSqliteProviderTests
{
    [Fact]
    public async Task Todo_CRUD_Roundtrip()
    {
        await using var ts = TempStore.Create();
        var p = ts.Provider;
        var todo = new TodoItem { Title = "写周报", Description = "本周进展", DueAt = DateTime.UtcNow.AddHours(2), Priority = TodoPriority.High, AgentId = "mock" };
        await p.UpsertTodoAsync(todo);

        var got = await p.GetTodoAsync(todo.Id);
        Assert.NotNull(got);
        Assert.Equal("写周报", got!.Title);
        Assert.Equal(TodoPriority.High, got.Priority);
        Assert.Equal("mock", got.AgentId);

        got.Status = TodoStatus.Done;
        await p.UpsertTodoAsync(got);
        Assert.Equal(TodoStatus.Done, (await p.GetTodoAsync(todo.Id))!.Status);

        Assert.True(await p.DeleteTodoAsync(todo.Id));
        // 默认列表过滤软删除
        var open = await p.ListTodosAsync(new TodoQuery());
        Assert.DoesNotContain(open, x => x.Id == todo.Id);
        // 含删除可见
        var all = await p.ListTodosAsync(new TodoQuery { IncludeDeleted = true });
        Assert.Contains(all, x => x.Id == todo.Id && x.Deleted);
    }

    [Fact]
    public async Task Todo_Upsert_RevMerge_NewerWins_OlderIgnored()
    {
        await using var ts = TempStore.Create();
        var p = ts.Provider;
        var a = new TodoItem { Title = "v1" };
        a.Rev = 5;
        await p.UpsertTodoAsync(a);

        // 用更低 rev 覆盖 → 应被忽略
        var stale = a.Clone(); stale.Title = "stale"; stale.Rev = 3;
        await p.UpsertTodoAsync(stale);
        Assert.Equal("v1", (await p.GetTodoAsync(a.Id))!.Title);

        // 用更高 rev 覆盖 → 生效
        var fresh = a.Clone(); fresh.Title = "v2"; fresh.Rev = 6;
        await p.UpsertTodoAsync(fresh);
        Assert.Equal("v2", (await p.GetTodoAsync(a.Id))!.Title);
    }

    [Fact]
    public async Task Todo_List_FilterByStatusAndSearch()
    {
        await using var ts = TempStore.Create();
        var p = ts.Provider;
        await p.UpsertTodoAsync(new TodoItem { Title = "买牛奶", Status = TodoStatus.Pending, Priority = TodoPriority.Low });
        await p.UpsertTodoAsync(new TodoItem { Title = "修电脑", Status = TodoStatus.Done, Priority = TodoPriority.High });
        await p.UpsertTodoAsync(new TodoItem { Title = "牛奶过敏记录", Status = TodoStatus.Pending, Priority = TodoPriority.Normal });

        var done = await p.ListTodosAsync(new TodoQuery { Statuses = new[] { TodoStatus.Done } });
        Assert.Single(done);
        Assert.Equal("修电脑", done[0].Title);

        var milk = await p.ListTodosAsync(new TodoQuery { SearchText = "牛奶" });
        Assert.Equal(2, milk.Count);

        var byPriority = await p.ListTodosAsync(new TodoQuery { Priorities = new[] { TodoPriority.High } });
        Assert.Single(byPriority);
    }

    [Fact]
    public async Task Note_CRUD_AndPinOrder()
    {
        await using var ts = TempStore.Create();
        var p = ts.Provider;
        await p.UpsertNoteAsync(new NoteItem { Content = "普通便签" });
        var pinned = new NoteItem { Content = "重要", Pinned = true };
        await p.UpsertNoteAsync(pinned);
        var list = await p.ListNotesAsync();
        Assert.Equal(2, list.Count);
        Assert.True(list[0].Pinned); // pinned 在前

        Assert.True(await p.DeleteNoteAsync(pinned.Id));
        var after = await p.ListNotesAsync();
        Assert.Single(after);
    }

    [Fact]
    public async Task Clipboard_AddListClear()
    {
        await using var ts = TempStore.Create();
        var p = ts.Provider;
        await p.AddClipboardAsync(new ClipboardEntry { Kind = ClipboardKind.Text, Text = "hello", Hash = IdGen.Hash("hello") });
        await p.AddClipboardAsync(new ClipboardEntry { Kind = ClipboardKind.Text, Text = "world", Hash = IdGen.Hash("world") });
        var list = await p.ListClipboardAsync();
        Assert.Equal(2, list.Count);
        Assert.All(list, e => Assert.Equal(ClipboardKind.Text, e.Kind));

        await p.ClearClipboardAsync();
        Assert.Empty(await p.ListClipboardAsync());
    }

    [Fact]
    public async Task Clipboard_Limit()
    {
        await using var ts = TempStore.Create();
        var p = ts.Provider;
        for (int i = 0; i < 10; i++)
            await p.AddClipboardAsync(new ClipboardEntry { Text = "item" + i });
        var top3 = await p.ListClipboardAsync(3);
        Assert.Equal(3, top3.Count);
    }

    [Fact]
    public async Task Task_CRUD()
    {
        await using var ts = TempStore.Create();
        var p = ts.Provider;
        var t = new ScheduledTaskItem { Name = "喝水", Action = TaskActionKind.Reminder, Schedule = ScheduleKind.Daily, TimeOfDayMinutes = 600 };
        await p.UpsertTaskAsync(t);
        var list = await p.ListTasksAsync();
        Assert.Single(list);
        Assert.Equal("喝水", list[0].Name);

        t.Enabled = false;
        await p.UpsertTaskAsync(t);
        Assert.Single(await p.ListTasksAsync(includeDisabled: true));
        Assert.Empty(await p.ListTasksAsync(includeDisabled: false));

        Assert.True(await p.DeleteTaskAsync(t.Id));
        Assert.Empty(await p.ListTasksAsync());
    }

    [Fact]
    public async Task ExportImport_PreservesAll()
    {
        await using var src = TempStore.Create("src");
        await using var dst = TempStore.Create("dst");
        await src.Provider.UpsertTodoAsync(new TodoItem { Title = "A" });
        await src.Provider.UpsertNoteAsync(new NoteItem { Content = "N" });
        await src.Provider.AddClipboardAsync(new ClipboardEntry { Text = "C" });
        await src.Provider.UpsertTaskAsync(new ScheduledTaskItem { Name = "T" });

        var snap = await src.Provider.ExportAllAsync();
        await dst.Provider.ImportAllAsync(snap);

        Assert.Single(await dst.Provider.ListTodosAsync(new TodoQuery()));
        Assert.Single(await dst.Provider.ListNotesAsync());
        Assert.Single(await dst.Provider.ListClipboardAsync());
        Assert.Single(await dst.Provider.ListTasksAsync());
    }

    [Fact]
    public async Task Health_IsOk()
    {
        await using var ts = TempStore.Create();
        var h = await ts.Provider.HealthAsync();
        Assert.True(h.Ok);
        Assert.Equal("local", h.Provider);
    }
}
