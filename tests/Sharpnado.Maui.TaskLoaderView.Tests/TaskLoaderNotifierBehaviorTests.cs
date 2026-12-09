#nullable enable

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;

using Microsoft.Maui.Controls;

using Sharpnado.TaskLoaderView;
using Sharpnado.Tasks;

using Xunit;

using LoaderView = global::Sharpnado.TaskLoaderView.TaskLoaderView;

namespace Sharpnado.Maui.TaskLoaderView.Tests;

// TaskMonitorConfiguration is process-wide static state, so these tests never run in parallel.
[CollectionDefinition(NotifierTestCollection.Name, DisableParallelization = true)]
public sealed class NotifierTestCollection
{
    public const string Name = "TaskLoaderNotifier behavior";
}

internal static class NotifierTestSupport
{
    public static async Task WaitUntilAsync(Func<bool> condition, string because, int timeoutMilliseconds = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMilliseconds);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new Xunit.Sdk.XunitException($"Timed out waiting for: {because}");
            }

            await Task.Delay(5);
        }
    }

    // Used for negative assertions: lets a (cancelled) late callback run if it was going to.
    public static async Task SettleAsync(ITaskMonitor monitor)
    {
        await monitor.TaskCompleted;
        await Task.Delay(50);
    }

    public static Task UnderlyingTask(ITaskMonitor monitor)
    {
        return monitor.Task;
    }

    public static void AssertInOrder(IReadOnlyList<string> actual, params string[] expected)
    {
        var index = 0;
        foreach (var name in expected)
        {
            var found = -1;
            for (var i = index; i < actual.Count; i++)
            {
                if (actual[i] == name)
                {
                    found = i;
                    break;
                }
            }

            if (found < 0)
            {
                throw new Xunit.Sdk.XunitException(
                    $"Expected '{name}' after position {index} in [{string.Join(", ", actual)}] " +
                    $"(expected order: {string.Join(" -> ", expected)})");
            }

            index = found + 1;
        }
    }

    public static async Task WaitForLoadingEndedAsync(ITaskLoaderNotifier notifier)
    {
        await WaitUntilAsync(() => !notifier.ShowLoader && !notifier.ShowRefresher, "loader and refresher hidden");
    }

    internal sealed class PropertyRecorder
    {
        private readonly object _sync = new();
        private readonly List<string> _names = new();

        public PropertyRecorder(INotifyPropertyChanged source)
        {
            source.PropertyChanged += (_, e) =>
            {
                lock (_sync)
                {
                    _names.Add(e.PropertyName ?? string.Empty);
                }
            };
        }

        public IReadOnlyList<string> Names
        {
            get
            {
                lock (_sync)
                {
                    return _names.ToArray();
                }
            }
        }

        public int Count(string name)
        {
            lock (_sync)
            {
                return _names.FindAll(n => n == name).Count;
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _names.Clear();
            }
        }
    }

    internal sealed class Gate<T>
    {
        private readonly object _sync = new();
        private readonly List<TaskCompletionSource<T>> _sources = new();
        private readonly List<bool> _flags = new();

        public int Calls
        {
            get
            {
                lock (_sync)
                {
                    return _sources.Count;
                }
            }
        }

        public IReadOnlyList<bool> RefreshFlags
        {
            get
            {
                lock (_sync)
                {
                    return _flags.ToArray();
                }
            }
        }

        public Task<T> Run(bool isRefreshing)
        {
            lock (_sync)
            {
                var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
                _sources.Add(source);
                _flags.Add(isRefreshing);
                return source.Task;
            }
        }

        public async Task<TaskCompletionSource<T>> WhenCalledAsync(int index = 0)
        {
            await WaitUntilAsync(() => Calls > index, $"loading source call #{index}");
            lock (_sync)
            {
                return _sources[index];
            }
        }

        public async Task SucceedAsync(T value, int index = 0)
        {
            (await WhenCalledAsync(index)).SetResult(value);
        }

        public async Task FailAsync(Exception exception, int index = 0)
        {
            (await WhenCalledAsync(index)).SetException(exception);
        }

        public async Task CancelAsync(int index = 0)
        {
            (await WhenCalledAsync(index)).SetCanceled();
        }
    }
}

[Collection(NotifierTestCollection.Name)]
public class NotStartedTaskLoaderNotifierTests
{
    [Fact]
    public void Exposes_not_started_sentinels()
    {
        var notifier = new NotStartedTaskLoaderNotifier();

        Assert.True(notifier.IsNotStarted);
        Assert.True(notifier.IsNotCompleted);
        Assert.False(notifier.IsCompleted);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
        Assert.False(notifier.IsSuccessfullyCompleted);
        Assert.False(notifier.IsCanceled);
        Assert.False(notifier.IsFaulted);
        Assert.Null(notifier.Error);
        Assert.False(notifier.ShowLoader);
        Assert.False(notifier.ShowRefresher);
        Assert.False(notifier.ShowResult);
        Assert.False(notifier.ShowError);
        Assert.False(notifier.ShowEmptyState);
        Assert.False(notifier.ShowErrorNotification);
        Assert.False(notifier.DisableEmptyState);
        Assert.Equal(TimeSpan.Zero, notifier.AutoResetDelay);
        Assert.Same(TaskMonitor.NotStartedTask, notifier.CurrentLoadingTask);
    }

    [Fact]
    public void Commands_are_a_shared_noop_and_cannot_be_replaced()
    {
        var notifier = new NotStartedTaskLoaderNotifier();

        Assert.Same(notifier.ResetCommand, notifier.ReloadCommand);
        Assert.Same(notifier.ResetCommand, notifier.RefreshCommand);
        Assert.True(notifier.ResetCommand.CanExecute(null));

        notifier.ResetCommand.Execute(null);
        notifier.ReloadCommand.Execute(null);
        notifier.RefreshCommand.Execute(null);

        ICommand replacement = notifier.ResetCommand;
        Assert.Throws<NotSupportedException>(() => notifier.ReloadCommand = replacement);
        Assert.Throws<NotSupportedException>(() => notifier.RefreshCommand = replacement);
    }

    [Fact]
    public void Load_reset_and_overloaded_do_nothing()
    {
        var notifier = new NotStartedTaskLoaderNotifier();
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        notifier.Load();
        notifier.Load(isRefreshing: true);
        notifier.Reset();
        notifier.OnTaskOverloaded();

        Assert.Empty(recorder.Names);
        Assert.True(notifier.IsNotStarted);
        Assert.False(notifier.ShowLoader);
        Assert.Same(TaskMonitor.NotStartedTask, notifier.CurrentLoadingTask);
    }
}

[Collection(NotifierTestCollection.Name)]
public class TaskLoaderNotifierBehaviorTests
{
    private static readonly TimeSpan AutoResetDelay = TimeSpan.FromMilliseconds(600);

    [Fact]
    public void Initial_state_is_not_started_sentinels()
    {
        var notifier = new TaskLoaderNotifier();

        Assert.True(notifier.IsNotStarted);
        Assert.True(notifier.IsNotCompleted);
        Assert.False(notifier.IsCompleted);
        Assert.False(notifier.IsSuccessfullyCompleted);
        Assert.False(notifier.IsFaulted);
        Assert.False(notifier.IsCanceled);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
        Assert.False(notifier.ShowLoader);
        Assert.False(notifier.ShowRefresher);
        Assert.False(notifier.ShowResult);
        Assert.False(notifier.ShowError);
        Assert.False(notifier.ShowEmptyState);
        Assert.False(notifier.ShowErrorNotification);
        Assert.Null(notifier.Error);
        Assert.False(notifier.DisableEmptyState);
        Assert.Equal(TimeSpan.Zero, notifier.AutoResetDelay);
        Assert.Equal("TaskLoaderNotifier", notifier.Tag);
        Assert.Same(TaskMonitor.NotStartedTask, notifier.CurrentLoadingTask);
        Assert.NotNull(notifier.ReloadCommand);
        Assert.NotNull(notifier.RefreshCommand);
        Assert.NotNull(notifier.ResetCommand);
    }

    [Fact]
    public async Task Initial_load_shows_loader_and_passes_refresh_flag()
    {
        var gate = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(gate.Run);

        notifier.Load();

        Assert.False(notifier.IsNotStarted);
        Assert.True(notifier.IsNotCompleted);
        Assert.False(notifier.IsCompleted);
        Assert.True(notifier.ShowLoader);
        Assert.True(notifier.IsRunningOrSuccessfullyCompleted);
        Assert.False(notifier.ShowRefresher);
        Assert.False(notifier.ShowResult);
        Assert.False(notifier.ShowError);
        Assert.False(notifier.ShowEmptyState);
        Assert.NotSame(TaskMonitor.NotStartedTask, notifier.CurrentLoadingTask);

        await gate.WhenCalledAsync();
        Assert.Equal(new[] { false }, gate.RefreshFlags);
    }

    [Fact]
    public async Task Refresh_load_shows_refresher_without_loader()
    {
        var gate = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(gate.Run);

        notifier.Load(isRefreshing: true);

        Assert.True(notifier.ShowRefresher);
        Assert.False(notifier.ShowLoader);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
        Assert.False(notifier.IsNotStarted);

        await gate.WhenCalledAsync();
        Assert.Equal(new[] { true }, gate.RefreshFlags);
    }

    [Fact]
    public async Task Success_shows_result_and_raises_in_order()
    {
        var gate = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(gate.Run);
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        notifier.Load();
        var monitor = notifier.CurrentLoadingTask!;
        await gate.WhenCalledAsync();
        recorder.Clear();

        await gate.SucceedAsync(1);
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);
        await monitor.TaskCompleted;

        Assert.True(notifier.IsSuccessfullyCompleted);
        Assert.True(notifier.IsCompleted);
        Assert.False(notifier.IsNotCompleted);
        Assert.False(notifier.IsFaulted);
        Assert.True(notifier.IsRunningOrSuccessfullyCompleted);
        Assert.False(notifier.ShowError);
        Assert.False(notifier.ShowEmptyState);
        Assert.Null(notifier.Error);
        NotifierTestSupport.AssertInOrder(
            recorder.Names,
            nameof(TaskLoaderNotifier.IsSuccessfullyCompleted),
            nameof(TaskLoaderNotifier.ShowResult));
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier.ShowLoader)) >= 1,
            "ShowLoader raised");
        Assert.Contains(nameof(TaskLoaderNotifier.ShowLoader), recorder.Names);
    }

    [Fact]
    public async Task Fault_on_initial_load_shows_error_and_not_notification()
    {
        var gate = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(gate.Run);
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);
        var exception = new InvalidOperationException("boom");

        notifier.Load();
        await gate.WhenCalledAsync();
        recorder.Clear();

        await gate.FailAsync(exception);
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowError, "ShowError");
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier.ShowErrorNotification)) >= 1,
            "ShowErrorNotification raised");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        Assert.Same(exception, notifier.Error);
        Assert.True(notifier.IsFaulted);
        Assert.True(notifier.IsCompleted);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
        Assert.False(notifier.ShowResult);
        Assert.False(notifier.ShowErrorNotification);
        NotifierTestSupport.AssertInOrder(
            recorder.Names,
            nameof(TaskLoaderNotifier.IsFaulted),
            nameof(TaskLoaderNotifier.Error),
            nameof(TaskLoaderNotifier.IsRunningOrSuccessfullyCompleted),
            nameof(TaskLoaderNotifier.ShowError),
            nameof(TaskLoaderNotifier.ShowErrorNotification));

        // ShowErrorNotification stays false but is still raised explicitly by OnTaskFaulted.
        Assert.Equal(1, recorder.Count(nameof(TaskLoaderNotifier.ShowErrorNotification)));
    }

    [Fact]
    public async Task Fault_on_refresh_shows_notification_and_keeps_result_visible()
    {
        var first = new NotifierTestSupport.Gate<int>();
        var second = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(first.Run);
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        notifier.Load();
        await first.SucceedAsync(1);
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.Load(second.Run, isRefreshing: true);
        await second.WhenCalledAsync();

        Assert.True(notifier.ShowResult);
        Assert.True(notifier.ShowRefresher);
        Assert.False(notifier.ShowLoader);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
        recorder.Clear();

        var exception = new InvalidOperationException("refresh failed");
        await second.FailAsync(exception);
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowErrorNotification, "ShowErrorNotification");
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier.ShowErrorNotification)) >= 2,
            "ShowErrorNotification raised twice");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        Assert.Same(exception, notifier.Error);
        Assert.True(notifier.ShowErrorNotification);
        Assert.False(notifier.ShowError);
        Assert.True(notifier.ShowResult);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);

        // SetAndRaise + the explicit RaisePropertyChanged in OnTaskFaulted.
        Assert.Equal(2, recorder.Count(nameof(TaskLoaderNotifier.ShowErrorNotification)));
    }

    [Fact]
    public async Task Initial_reload_after_refresh_error_clears_error_but_not_notification()
    {
        var first = new NotifierTestSupport.Gate<int>();
        var second = new NotifierTestSupport.Gate<int>();
        var third = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(first.Run);

        notifier.Load();
        await first.SucceedAsync(1);
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.Load(second.Run, isRefreshing: true);
        await second.FailAsync(new InvalidOperationException("refresh failed"));
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowErrorNotification, "ShowErrorNotification");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.Load(third.Run);

        Assert.Null(notifier.Error);
        Assert.False(notifier.ShowError);
        Assert.False(notifier.ShowResult);
        Assert.True(notifier.ShowLoader);
        Assert.True(notifier.ShowErrorNotification);
    }

    [Fact]
    public async Task Current_task_cancellation_is_reported_as_fault_when_configured()
    {
        var original = TaskMonitorConfiguration.ConsiderCanceledAsFaulted;
        TaskMonitorConfiguration.ConsiderCanceledAsFaulted = true;
        try
        {
            var gate = new NotifierTestSupport.Gate<int>();
            var notifier = new TaskLoaderNotifier(gate.Run);

            notifier.Load();
            await gate.CancelAsync();
            await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowError, "ShowError");
            await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

            Assert.IsAssignableFrom<OperationCanceledException>(notifier.Error);
            Assert.False(notifier.ShowResult);
            Assert.False(notifier.ShowErrorNotification);
            Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
        }
        finally
        {
            TaskMonitorConfiguration.ConsiderCanceledAsFaulted = original;
        }
    }

    [Fact]
    public async Task Task_completed_never_throws_while_underlying_task_does()
    {
        var gate = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(gate.Run);

        notifier.Load();
        var monitor = notifier.CurrentLoadingTask!;
        await gate.FailAsync(new InvalidOperationException("boom"));

        Assert.Null(await Record.ExceptionAsync(() => monitor.TaskCompleted));
        Assert.True(monitor.IsFaulted);

        var underlying = NotifierTestSupport.UnderlyingTask(monitor);
        if (underlying != null)
        {
            Assert.NotSame(monitor.TaskCompleted, underlying);
            Assert.NotNull(await Record.ExceptionAsync(() => underlying));
        }
    }

    [Fact]
    public async Task Overloaded_task_cannot_update_state_after_a_new_load()
    {
        var stale = new NotifierTestSupport.Gate<int>();
        var current = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(stale.Run);

        notifier.Load();
        var staleMonitor = notifier.CurrentLoadingTask!;
        await stale.WhenCalledAsync();

        notifier.Load(current.Run);
        var currentMonitor = notifier.CurrentLoadingTask!;
        await current.WhenCalledAsync();
        Assert.NotSame(staleMonitor, currentMonitor);

        await stale.SucceedAsync(1);
        await NotifierTestSupport.SettleAsync(staleMonitor);

        Assert.False(notifier.ShowResult);
        Assert.True(notifier.ShowLoader);
        Assert.Same(currentMonitor, notifier.CurrentLoadingTask);

        await current.SucceedAsync(2);
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);
    }

    [Fact]
    public async Task Overloaded_task_fault_is_ignored()
    {
        var stale = new NotifierTestSupport.Gate<int>();
        var current = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(stale.Run);

        notifier.Load();
        var staleMonitor = notifier.CurrentLoadingTask!;
        await stale.WhenCalledAsync();

        notifier.Load(current.Run);
        await current.WhenCalledAsync();

        await stale.FailAsync(new InvalidOperationException("stale"));
        await NotifierTestSupport.SettleAsync(staleMonitor);

        Assert.Null(notifier.Error);
        Assert.False(notifier.ShowError);
        Assert.True(notifier.ShowLoader);
    }

    [Fact]
    public async Task Overloading_an_initial_load_with_a_refresh_swaps_loader_for_refresher()
    {
        var stale = new NotifierTestSupport.Gate<int>();
        var current = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(stale.Run);

        notifier.Load();
        await stale.WhenCalledAsync();

        notifier.Load(current.Run, isRefreshing: true);
        await current.WhenCalledAsync();

        Assert.False(notifier.ShowLoader);
        Assert.True(notifier.ShowRefresher);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
    }

    [Fact]
    public async Task OnTaskOverloaded_cancels_callbacks_of_the_running_task_but_keeps_states()
    {
        var gate = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(gate.Run);

        notifier.Load();
        var monitor = notifier.CurrentLoadingTask!;
        await gate.WhenCalledAsync();

        notifier.OnTaskOverloaded();
        Assert.True(notifier.ShowLoader);

        await gate.SucceedAsync(1);
        await NotifierTestSupport.SettleAsync(monitor);

        Assert.True(notifier.ShowLoader);
        Assert.False(notifier.ShowResult);
        Assert.True(notifier.IsRunningOrSuccessfullyCompleted);
    }

    [Fact]
    public void OnTaskOverloaded_does_nothing_when_not_started()
    {
        var notifier = new TaskLoaderNotifier();
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        notifier.OnTaskOverloaded();

        Assert.Empty(recorder.Names);
        Assert.True(notifier.IsNotStarted);
    }

    [Fact]
    public async Task Reset_restores_sentinels_and_suppresses_late_callbacks()
    {
        var gate = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(gate.Run);

        notifier.Load();
        var monitor = notifier.CurrentLoadingTask!;
        await gate.WhenCalledAsync();

        notifier.Reset();

        Assert.True(notifier.IsNotStarted);
        Assert.Same(TaskMonitor.NotStartedTask, notifier.CurrentLoadingTask);
        Assert.False(notifier.ShowLoader);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);

        await gate.SucceedAsync(1);
        await NotifierTestSupport.SettleAsync(monitor);

        Assert.True(notifier.IsNotStarted);
        Assert.False(notifier.ShowResult);
        Assert.False(notifier.ShowLoader);
        Assert.False(notifier.IsSuccessfullyCompleted);
    }

    [Fact]
    public async Task Reset_after_fault_clears_error_and_raises_state_changes_last()
    {
        var gate = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(gate.Run);
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        notifier.Load();
        await gate.FailAsync(new InvalidOperationException("boom"));
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowError, "ShowError");
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier.ShowErrorNotification)) >= 1
                && recorder.Count(nameof(TaskLoaderNotifier.IsNotStarted)) >= 2,
            "fault and completion callbacks finished");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);
        recorder.Clear();

        notifier.ResetCommand.Execute(null);

        Assert.Null(notifier.Error);
        Assert.False(notifier.ShowError);
        Assert.False(notifier.ShowErrorNotification);
        Assert.False(notifier.IsFaulted);
        Assert.True(notifier.IsNotStarted);
        Assert.Equal(
            new[]
            {
                nameof(TaskLoaderNotifier.IsCompleted),
                nameof(TaskLoaderNotifier.IsNotCompleted),
                nameof(TaskLoaderNotifier.IsNotStarted),
                nameof(TaskLoaderNotifier.IsSuccessfullyCompleted),
                nameof(TaskLoaderNotifier.IsFaulted),
            },
            Tail(recorder.Names, 5));
    }

    [Fact]
    public async Task Load_with_a_new_source_replaces_the_stored_source()
    {
        var first = new NotifierTestSupport.Gate<int>();
        var second = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(first.Run);

        notifier.Load(second.Run);
        await second.WhenCalledAsync();
        Assert.Equal(0, first.Calls);

        await second.SucceedAsync(1);
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.Load();
        await second.WhenCalledAsync(1);
        Assert.Equal(0, first.Calls);
    }

    [Fact]
    public async Task Reload_and_refresh_commands_use_the_current_source_with_matching_flags()
    {
        var first = new NotifierTestSupport.Gate<int>();
        var updated = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(first.Run);

        notifier.ReloadCommand.Execute(null);
        await first.WhenCalledAsync();
        await first.SucceedAsync(1);
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.UpdateLoadingTaskSource(updated.Run);
        notifier.RefreshCommand.Execute(null);
        await updated.WhenCalledAsync();

        Assert.Equal(new[] { false }, first.RefreshFlags);
        Assert.Equal(new[] { true }, updated.RefreshFlags);
        Assert.True(notifier.ShowRefresher);
    }

    [Fact]
    public async Task Auto_reset_returns_to_not_started_after_success()
    {
        var gate = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(AutoResetDelay, gate.Run);
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        Assert.Equal(AutoResetDelay, notifier.AutoResetDelay);

        notifier.Load();
        await gate.SucceedAsync(1);
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier.ShowResult)) >= 1,
            "ShowResult raised");
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier.ShowResult)) >= 2 && notifier.IsNotStarted,
            "auto reset");

        Assert.False(notifier.ShowResult);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
        Assert.Same(TaskMonitor.NotStartedTask, notifier.CurrentLoadingTask);
    }

    [Fact]
    public async Task Auto_reset_also_clears_a_fault()
    {
        var gate = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(AutoResetDelay, gate.Run);
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        notifier.Load();
        await gate.FailAsync(new InvalidOperationException("boom"));
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier.ShowError)) >= 1,
            "ShowError raised");
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier.ShowError)) >= 2 && notifier.IsNotStarted,
            "auto reset");

        Assert.Null(notifier.Error);
        Assert.False(notifier.ShowError);
    }

    [Fact]
    public async Task Auto_reset_of_a_previous_load_wipes_a_newer_running_load()
    {
        var first = new NotifierTestSupport.Gate<int>();
        var newer = new NotifierTestSupport.Gate<int>();
        var notifier = new TaskLoaderNotifier(AutoResetDelay, first.Run);

        notifier.Load();
        await first.SucceedAsync(1);
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.Load(newer.Run);
        var newerMonitor = notifier.CurrentLoadingTask!;
        await newer.WhenCalledAsync();
        Assert.True(notifier.ShowLoader);

        await NotifierTestSupport.WaitUntilAsync(() => notifier.IsNotStarted, "auto reset of the first load");

        Assert.False(notifier.ShowLoader);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);

        await newer.SucceedAsync(2);
        await NotifierTestSupport.SettleAsync(newerMonitor);

        Assert.True(notifier.IsNotStarted);
        Assert.False(notifier.ShowResult);
    }

    [Fact]
    public async Task Current_task_cancellation_is_not_a_fault_by_default()
    {
        var original = TaskMonitorConfiguration.ConsiderCanceledAsFaulted;
        TaskMonitorConfiguration.ConsiderCanceledAsFaulted = false;
        try
        {
            var gate = new NotifierTestSupport.Gate<int>();
            var notifier = new TaskLoaderNotifier(gate.Run);

            notifier.Load();
            var monitor = notifier.CurrentLoadingTask!;
            await gate.CancelAsync();
            await monitor.TaskCompleted;
            await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

            Assert.True(notifier.IsCanceled);
            Assert.True(notifier.IsCompleted);
            Assert.False(notifier.IsFaulted);
            Assert.False(notifier.IsSuccessfullyCompleted);
            Assert.Null(notifier.Error);
            Assert.False(notifier.ShowError);
            Assert.False(notifier.ShowErrorNotification);
            Assert.False(notifier.ShowResult);
            Assert.False(notifier.ShowEmptyState);
            Assert.Same(monitor, notifier.CurrentLoadingTask);
        }
        finally
        {
            TaskMonitorConfiguration.ConsiderCanceledAsFaulted = original;
        }
    }

    private static string[] Tail(IReadOnlyList<string> names, int count)
    {
        var result = new string[count];
        for (var i = 0; i < count; i++)
        {
            result[i] = names[names.Count - count + i];
        }

        return result;
    }
}

[Collection(NotifierTestCollection.Name)]
public class TaskLoaderNotifierOfTBehaviorTests
{
    private static readonly TimeSpan AutoResetDelay = TimeSpan.FromMilliseconds(600);

    public static IEnumerable<object?[]> EmptyDetectionCases()
    {
        yield return new object?[] { "null", null, true };
        yield return new object?[] { "empty list", new List<int>(), true };
        yield return new object?[] { "empty array", Array.Empty<int>(), true };
        yield return new object?[] { "empty dictionary", new Dictionary<int, int>(), true };
        yield return new object?[] { "non-empty list", new List<int> { 1 }, false };
        yield return new object?[] { "empty string", string.Empty, false };
        yield return new object?[] { "boxed default int", 0, false };

        // Only the non-generic ICollection is considered by the notifier.
        yield return new object?[] { "empty HashSet (generic collection only)", new HashSet<int>(), false };
        yield return new object?[] { "empty lazy enumerable", EmptyEnumerable(), false };
    }

    [Fact]
    public void Initial_state_is_not_started_sentinels()
    {
        var notifier = new TaskLoaderNotifier<string>();

        Assert.True(notifier.IsNotStarted);
        Assert.True(notifier.IsNotCompleted);
        Assert.False(notifier.IsCompleted);
        Assert.False(notifier.IsSuccessfullyCompleted);
        Assert.False(notifier.IsFaulted);
        Assert.False(notifier.IsCanceled);
        Assert.False(notifier.ShowLoader);
        Assert.False(notifier.ShowRefresher);
        Assert.False(notifier.ShowResult);
        Assert.False(notifier.ShowError);
        Assert.False(notifier.ShowEmptyState);
        Assert.False(notifier.ShowErrorNotification);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
        Assert.Null(notifier.Error);
        Assert.Null(notifier.Result);
        Assert.False(notifier.DisableEmptyState);
        Assert.Equal(TimeSpan.Zero, notifier.AutoResetDelay);
        Assert.Equal("TaskLoaderNotifier<String>", notifier.Tag);
        Assert.Same(TaskMonitor<string>.NotStartedTask, notifier.CurrentLoadingTask);
    }

    [Fact]
    public void Constructors_configure_empty_state_and_auto_reset()
    {
        var disabled = new TaskLoaderNotifier<string>(disableEmptyState: true);
        var delayed = new TaskLoaderNotifier<string>(TimeSpan.FromSeconds(3));

        Assert.True(disabled.DisableEmptyState);
        Assert.Equal(TimeSpan.Zero, disabled.AutoResetDelay);
        Assert.False(delayed.DisableEmptyState);
        Assert.Equal(TimeSpan.FromSeconds(3), delayed.AutoResetDelay);
    }

    [Fact]
    public void Load_without_a_source_throws()
    {
        var notifier = new TaskLoaderNotifier<string>();

        Assert.Throws<ArgumentNullException>(() => notifier.Load());
        Assert.Throws<ArgumentNullException>(() => notifier.Load(isRefreshing: true));
        Assert.True(notifier.IsNotStarted);
    }

    [Fact]
    public void Load_with_a_null_source_while_not_started_is_ignored()
    {
        var notifier = new TaskLoaderNotifier<string>();
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        notifier.Load((Func<bool, Task<string>>)null!);

        Assert.Empty(recorder.Names);
        Assert.True(notifier.IsNotStarted);
        Assert.False(notifier.ShowLoader);
    }

    [Fact]
    public async Task Initial_load_shows_loader_and_passes_refresh_flag()
    {
        var gate = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(gate.Run);

        notifier.Load();

        Assert.False(notifier.IsNotStarted);
        Assert.True(notifier.IsNotCompleted);
        Assert.True(notifier.ShowLoader);
        Assert.True(notifier.IsRunningOrSuccessfullyCompleted);
        Assert.False(notifier.ShowRefresher);
        Assert.False(notifier.ShowResult);
        Assert.False(notifier.ShowEmptyState);
        Assert.NotSame(TaskMonitor<string>.NotStartedTask, notifier.CurrentLoadingTask);

        await gate.WhenCalledAsync();
        Assert.Equal(new[] { false }, gate.RefreshFlags);
    }

    [Fact]
    public async Task Refresh_load_shows_refresher_without_loader()
    {
        var gate = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(gate.Run);

        notifier.Load(isRefreshing: true);

        Assert.True(notifier.ShowRefresher);
        Assert.False(notifier.ShowLoader);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);

        await gate.WhenCalledAsync();
        Assert.Equal(new[] { true }, gate.RefreshFlags);
    }

    [Fact]
    public async Task Success_sets_result_before_state_notifications()
    {
        var gate = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(gate.Run);
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        notifier.Load();
        var monitor = notifier.CurrentLoadingTask!;
        await gate.WhenCalledAsync();
        recorder.Clear();

        await gate.SucceedAsync("hello");
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);
        await monitor.TaskCompleted;

        Assert.Equal("hello", notifier.Result);
        Assert.True(notifier.IsSuccessfullyCompleted);
        Assert.False(notifier.ShowEmptyState);
        Assert.True(notifier.IsRunningOrSuccessfullyCompleted);
        NotifierTestSupport.AssertInOrder(
            recorder.Names,
            nameof(TaskLoaderNotifier<string>.Result),
            nameof(TaskLoaderNotifier<string>.IsSuccessfullyCompleted),
            nameof(TaskLoaderNotifier<string>.ShowResult));
    }

    [Theory]
    [MemberData(nameof(EmptyDetectionCases))]
    public async Task Empty_detection_matches_current_rules(string label, object? value, bool expectEmpty)
    {
        var gate = new NotifierTestSupport.Gate<object?>();
        var notifier = new TaskLoaderNotifier<object?>(gate.Run, false, TimeSpan.Zero);

        notifier.Load();
        await gate.SucceedAsync(value);
        await NotifierTestSupport.WaitUntilAsync(
            () => notifier.ShowResult || (notifier.ShowEmptyState && !notifier.IsRunningOrSuccessfullyCompleted),
            $"outcome for {label}");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        Assert.Equal(expectEmpty, notifier.ShowEmptyState);
        Assert.Equal(!expectEmpty, notifier.ShowResult);
        Assert.Equal(!expectEmpty, notifier.IsRunningOrSuccessfullyCompleted);
        Assert.True(notifier.IsSuccessfullyCompleted);
        Assert.Same(value, notifier.Result);
    }

    [Fact]
    public async Task Empty_result_raises_result_then_empty_state_then_stops_running()
    {
        var gate = new NotifierTestSupport.Gate<List<int>>();
        var notifier = new TaskLoaderNotifier<List<int>>(gate.Run);
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        notifier.Load();
        await gate.WhenCalledAsync();
        recorder.Clear();

        await gate.SucceedAsync(new List<int>());
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier<List<int>>.IsRunningOrSuccessfullyCompleted)) >= 1
                && recorder.Count(nameof(TaskLoaderNotifier<List<int>>.ShowEmptyState)) >= 1,
            "ShowEmptyState");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        NotifierTestSupport.AssertInOrder(
            recorder.Names,
            nameof(TaskLoaderNotifier<List<int>>.Result),
            nameof(TaskLoaderNotifier<List<int>>.IsSuccessfullyCompleted),
            nameof(TaskLoaderNotifier<List<int>>.ShowEmptyState),
            nameof(TaskLoaderNotifier<List<int>>.IsRunningOrSuccessfullyCompleted));
        Assert.False(notifier.ShowResult);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disable_empty_state_shows_result_even_for_null_or_empty(bool useNull)
    {
        var gate = new NotifierTestSupport.Gate<List<int>?>();
        var notifier = new TaskLoaderNotifier<List<int>?>(gate.Run, true, TimeSpan.Zero);

        notifier.Load();
        await gate.SucceedAsync(useNull ? null : new List<int>());
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult || notifier.ShowEmptyState, "outcome");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        Assert.True(notifier.DisableEmptyState);
        Assert.True(notifier.ShowResult);
        Assert.False(notifier.ShowEmptyState);
        Assert.True(notifier.IsRunningOrSuccessfullyCompleted);
    }

    [Fact]
    public async Task Fault_on_initial_load_shows_error_and_keeps_previous_result()
    {
        var first = new NotifierTestSupport.Gate<string>();
        var second = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(first.Run);
        var exception = new InvalidOperationException("boom");

        notifier.Load();
        await first.SucceedAsync("kept");
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.Load(second.Run);
        await second.WhenCalledAsync();

        // Result is not cleared by a new initial load nor by its failure.
        Assert.Equal("kept", notifier.Result);
        Assert.False(notifier.ShowResult);

        await second.FailAsync(exception);
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowError, "ShowError");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        Assert.Same(exception, notifier.Error);
        Assert.False(notifier.ShowErrorNotification);
        Assert.False(notifier.ShowResult);
        Assert.Equal("kept", notifier.Result);
    }

    [Fact]
    public async Task Fault_on_refresh_shows_notification_and_preserves_result_and_result_view()
    {
        var first = new NotifierTestSupport.Gate<string>();
        var second = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(first.Run);

        notifier.Load();
        await first.SucceedAsync("kept");
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.Load(second.Run, isRefreshing: true);
        await second.WhenCalledAsync();

        Assert.Equal("kept", notifier.Result);
        Assert.True(notifier.ShowResult);
        Assert.True(notifier.ShowRefresher);

        await second.FailAsync(new InvalidOperationException("refresh failed"));
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowErrorNotification, "ShowErrorNotification");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        Assert.False(notifier.ShowError);
        Assert.True(notifier.ShowResult);
        Assert.Equal("kept", notifier.Result);
    }

    [Fact]
    public async Task Successful_refresh_replaces_result()
    {
        var first = new NotifierTestSupport.Gate<string>();
        var second = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(first.Run);

        notifier.Load();
        await first.SucceedAsync("old");
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.Load(second.Run, isRefreshing: true);
        await second.SucceedAsync("new");
        await NotifierTestSupport.WaitUntilAsync(() => notifier.Result == "new", "refreshed result");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        Assert.True(notifier.ShowResult);
        Assert.False(notifier.ShowRefresher);
    }

    [Fact]
    public async Task Current_task_cancellation_is_reported_as_fault_when_configured()
    {
        var original = TaskMonitorConfiguration.ConsiderCanceledAsFaulted;
        TaskMonitorConfiguration.ConsiderCanceledAsFaulted = true;
        try
        {
            var gate = new NotifierTestSupport.Gate<string>();
            var notifier = new TaskLoaderNotifier<string>(gate.Run);

            notifier.Load();
            await gate.CancelAsync();
            await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowError, "ShowError");
            await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

            Assert.IsAssignableFrom<OperationCanceledException>(notifier.Error);
            Assert.False(notifier.ShowResult);
            Assert.Null(notifier.Result);
        }
        finally
        {
            TaskMonitorConfiguration.ConsiderCanceledAsFaulted = original;
        }
    }

    [Fact]
    public async Task Task_completed_never_throws_while_underlying_task_does()
    {
        var gate = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(gate.Run);

        notifier.Load();
        var monitor = notifier.CurrentLoadingTask!;
        await gate.FailAsync(new InvalidOperationException("boom"));

        Assert.Null(await Record.ExceptionAsync(() => monitor.TaskCompleted));
        Assert.True(monitor.IsFaulted);

        var underlying = NotifierTestSupport.UnderlyingTask(monitor);
        if (underlying != null)
        {
            Assert.NotSame(monitor.TaskCompleted, underlying);
            Assert.NotNull(await Record.ExceptionAsync(() => underlying));
        }
    }

    [Fact]
    public async Task Overloaded_task_cannot_update_result_or_state()
    {
        var stale = new NotifierTestSupport.Gate<string>();
        var current = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(stale.Run);

        notifier.Load();
        var staleMonitor = notifier.CurrentLoadingTask!;
        await stale.WhenCalledAsync();

        notifier.Load(current.Run);
        await current.WhenCalledAsync();

        await stale.SucceedAsync("stale");
        await NotifierTestSupport.SettleAsync(staleMonitor);

        Assert.Null(notifier.Result);
        Assert.False(notifier.ShowResult);
        Assert.True(notifier.ShowLoader);

        await current.SucceedAsync("current");
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);
        Assert.Equal("current", notifier.Result);
    }

    [Fact]
    public async Task Overloaded_task_fault_is_ignored()
    {
        var stale = new NotifierTestSupport.Gate<string>();
        var current = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(stale.Run);

        notifier.Load();
        var staleMonitor = notifier.CurrentLoadingTask!;
        await stale.WhenCalledAsync();

        notifier.Load(current.Run);
        await current.WhenCalledAsync();

        await stale.FailAsync(new InvalidOperationException("stale"));
        await NotifierTestSupport.SettleAsync(staleMonitor);

        Assert.Null(notifier.Error);
        Assert.False(notifier.ShowError);
        Assert.True(notifier.ShowLoader);
    }

    [Fact]
    public async Task Reset_clears_result_and_suppresses_late_callbacks()
    {
        var first = new NotifierTestSupport.Gate<string>();
        var second = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(first.Run);
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        notifier.Load();
        await first.SucceedAsync("value");
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.Load(second.Run, isRefreshing: true);
        var pending = notifier.CurrentLoadingTask!;
        await second.WhenCalledAsync();
        recorder.Clear();

        notifier.Reset();

        Assert.Null(notifier.Result);
        Assert.True(notifier.IsNotStarted);
        Assert.Same(TaskMonitor<string>.NotStartedTask, notifier.CurrentLoadingTask);
        Assert.False(notifier.ShowResult);
        Assert.False(notifier.ShowRefresher);
        Assert.Equal(nameof(TaskLoaderNotifier<string>.Result), recorder.Names[recorder.Names.Count - 1]);

        await second.SucceedAsync("late");
        await NotifierTestSupport.SettleAsync(pending);

        Assert.Null(notifier.Result);
        Assert.True(notifier.IsNotStarted);
        Assert.False(notifier.ShowResult);
    }

    [Fact]
    public async Task Reload_and_refresh_commands_use_the_current_source_with_matching_flags()
    {
        var first = new NotifierTestSupport.Gate<string>();
        var updated = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(first.Run);

        notifier.ReloadCommand.Execute(null);
        await first.SucceedAsync("one");
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.UpdateLoadingTaskSource(updated.Run);
        notifier.RefreshCommand.Execute(null);
        await updated.WhenCalledAsync();

        Assert.Equal(new[] { false }, first.RefreshFlags);
        Assert.Equal(new[] { true }, updated.RefreshFlags);
        Assert.True(notifier.ShowRefresher);
    }

    [Fact]
    public async Task Auto_reset_clears_result_and_returns_to_not_started()
    {
        var gate = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(gate.Run, false, AutoResetDelay);
        var recorder = new NotifierTestSupport.PropertyRecorder(notifier);

        Assert.Equal(AutoResetDelay, notifier.AutoResetDelay);

        notifier.Load();
        await gate.SucceedAsync("value");
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier<string>.ShowResult)) >= 1,
            "ShowResult raised");
        await NotifierTestSupport.WaitUntilAsync(
            () => recorder.Count(nameof(TaskLoaderNotifier<string>.ShowResult)) >= 2 && notifier.IsNotStarted,
            "auto reset");

        Assert.Null(notifier.Result);
        Assert.False(notifier.ShowResult);
        Assert.Same(TaskMonitor<string>.NotStartedTask, notifier.CurrentLoadingTask);
    }

    [Fact]
    public async Task Auto_reset_of_a_previous_load_wipes_a_newer_running_load()
    {
        var first = new NotifierTestSupport.Gate<string>();
        var newer = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(first.Run, false, AutoResetDelay);

        notifier.Load();
        await first.SucceedAsync("first");
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        notifier.Load(newer.Run);
        var newerMonitor = notifier.CurrentLoadingTask!;
        await newer.WhenCalledAsync();
        Assert.True(notifier.ShowLoader);

        await NotifierTestSupport.WaitUntilAsync(() => notifier.IsNotStarted, "auto reset of the first load");

        Assert.False(notifier.ShowLoader);
        Assert.False(notifier.IsRunningOrSuccessfullyCompleted);
        Assert.Null(notifier.Result);

        await newer.SucceedAsync("newer");
        await NotifierTestSupport.SettleAsync(newerMonitor);

        Assert.True(notifier.IsNotStarted);
        Assert.False(notifier.ShowResult);
        Assert.Null(notifier.Result);
    }

    [Fact]
    public async Task Current_task_cancellation_is_not_a_fault_by_default()
    {
        var original = TaskMonitorConfiguration.ConsiderCanceledAsFaulted;
        TaskMonitorConfiguration.ConsiderCanceledAsFaulted = false;
        try
        {
            var gate = new NotifierTestSupport.Gate<string>();
            var notifier = new TaskLoaderNotifier<string>(gate.Run);

            notifier.Load();
            var monitor = notifier.CurrentLoadingTask!;
            await gate.CancelAsync();
            await monitor.TaskCompleted;
            await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

            Assert.True(notifier.IsCanceled);
            Assert.True(notifier.IsCompleted);
            Assert.False(notifier.IsFaulted);
            Assert.False(notifier.IsSuccessfullyCompleted);
            Assert.Null(notifier.Error);
            Assert.Null(notifier.Result);
            Assert.False(notifier.ShowError);
            Assert.False(notifier.ShowErrorNotification);
            Assert.False(notifier.ShowResult);
            Assert.False(notifier.ShowEmptyState);
            Assert.Same(monitor, notifier.CurrentLoadingTask);
        }
        finally
        {
            TaskMonitorConfiguration.ConsiderCanceledAsFaulted = original;
        }
    }

    private static IEnumerable<int> EmptyEnumerable()
    {
        yield break;
    }
}

[Collection(NotifierTestCollection.Name)]
public class TaskLoaderNotifierBindingTests
{
    [Fact]
    public void Views_expose_notifier_bindable_properties()
    {
        Assert.Equal("TaskLoaderNotifier", LoaderView.TaskLoaderNotifierProperty.PropertyName);
        Assert.Equal(typeof(ITaskLoaderNotifier), LoaderView.TaskLoaderNotifierProperty.ReturnType);
        Assert.Equal("TaskLoaderNotifier", TemplatedTaskLoader.TaskLoaderNotifierProperty.PropertyName);
        Assert.Equal(typeof(ITaskLoaderNotifier), TemplatedTaskLoader.TaskLoaderNotifierProperty.ReturnType);
    }

    // The TemplatedTaskLoader tests below create ContentView/ControlTemplate instances without a MAUI host.
    // They only rely on managed MAUI Controls types, but cannot be verified without running them in the target test environment.
    [Fact]
    public async Task Templated_loader_switches_control_template_with_notifier_states()
    {
        var (loader, templates) = CreateLoader();
        var gate = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(gate.Run);

        loader.TaskLoaderNotifier = notifier;
        Assert.Null(loader.ControlTemplate);

        notifier.Load();
        Assert.Same(templates.Loading, loader.ControlTemplate);

        await gate.SucceedAsync("value");
        await NotifierTestSupport.WaitUntilAsync(
            () => ReferenceEquals(loader.ControlTemplate, templates.Result),
            "result template");
    }

    [Fact]
    public async Task Templated_loader_shows_error_template_on_fault_and_empty_template_on_empty_result()
    {
        var (loader, templates) = CreateLoader();
        var faulting = new NotifierTestSupport.Gate<string>();
        var empty = new NotifierTestSupport.Gate<List<int>>();
        var errorNotifier = new TaskLoaderNotifier<string>(faulting.Run);
        var emptyNotifier = new TaskLoaderNotifier<List<int>>(empty.Run);

        loader.TaskLoaderNotifier = errorNotifier;
        errorNotifier.Load();
        await faulting.FailAsync(new InvalidOperationException("boom"));
        await NotifierTestSupport.WaitUntilAsync(
            () => ReferenceEquals(loader.ControlTemplate, templates.Error),
            "error template");

        loader.TaskLoaderNotifier = emptyNotifier;
        emptyNotifier.Load();
        await empty.SucceedAsync(new List<int>());
        await NotifierTestSupport.WaitUntilAsync(
            () => ReferenceEquals(loader.ControlTemplate, templates.Empty),
            "empty template");
    }

    [Fact]
    public async Task Templated_loader_does_not_fall_back_to_result_template_for_notifier_events()
    {
        var loader = new TemplatedTaskLoader { ResultControlTemplate = CreateTemplate() };
        var first = new NotifierTestSupport.Gate<string>();
        var second = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(first.Run);

        notifier.Load();
        await first.SucceedAsync("value");
        await NotifierTestSupport.WaitUntilAsync(() => notifier.ShowResult, "ShowResult");
        await NotifierTestSupport.WaitForLoadingEndedAsync(notifier);

        loader.TaskLoaderNotifier = notifier;
        Assert.Same(loader.ResultControlTemplate, loader.ControlTemplate);

        notifier.Load(second.Run);

        Assert.Null(loader.ControlTemplate);
    }

    [Fact]
    public async Task Templated_loader_falls_back_to_result_template_when_assigned_to_a_running_notifier()
    {
        var loader = new TemplatedTaskLoader { ResultControlTemplate = CreateTemplate() };
        var gate = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(gate.Run);

        notifier.Load();
        await gate.WhenCalledAsync();

        loader.TaskLoaderNotifier = notifier;

        Assert.True(notifier.ShowLoader);
        Assert.Same(loader.ResultControlTemplate, loader.ControlTemplate);
    }

    [Fact]
    public async Task Templated_loader_unsubscribes_from_the_replaced_notifier()
    {
        var (loader, templates) = CreateLoader();
        var oldGate = new NotifierTestSupport.Gate<string>();
        var newGate = new NotifierTestSupport.Gate<string>();
        var oldNotifier = new TaskLoaderNotifier<string>(oldGate.Run);
        var newNotifier = new TaskLoaderNotifier<string>(newGate.Run);

        loader.TaskLoaderNotifier = oldNotifier;
        loader.TaskLoaderNotifier = newNotifier;

        oldNotifier.Load();
        await oldGate.WhenCalledAsync();
        Assert.Null(loader.ControlTemplate);

        newNotifier.Load();
        Assert.Same(templates.Loading, loader.ControlTemplate);

        loader.TaskLoaderNotifier = null;
        await newGate.SucceedAsync("value");
        await NotifierTestSupport.WaitUntilAsync(() => newNotifier.ShowResult, "ShowResult");
        Assert.Same(templates.Loading, loader.ControlTemplate);
    }

    [Fact]
    public async Task Templated_loader_raises_template_loaded_event_when_the_template_is_applied()
    {
        var (loader, _) = CreateLoader();
        var gate = new NotifierTestSupport.Gate<string>();
        var notifier = new TaskLoaderNotifier<string>(gate.Run);
        var loadingLoaded = 0;
        var resultLoaded = 0;
        loader.LoadingControlTemplateLoaded += (_, _) => loadingLoaded++;
        loader.ResultControlTemplateLoaded += (_, _) => resultLoaded++;

        loader.TaskLoaderNotifier = notifier;
        notifier.Load();
        await NotifierTestSupport.WaitUntilAsync(() => loadingLoaded == 1, "loading template loaded");

        await gate.SucceedAsync("value");
        await NotifierTestSupport.WaitUntilAsync(() => resultLoaded == 1, "result template loaded");
        Assert.Equal(1, loadingLoaded);
    }

    private static ControlTemplate CreateTemplate() => new ControlTemplate(() => new Grid());

    private static (TemplatedTaskLoader Loader, (ControlTemplate Result, ControlTemplate Loading, ControlTemplate Error, ControlTemplate Empty) Templates) CreateLoader()
    {
        var templates = (Result: CreateTemplate(), Loading: CreateTemplate(), Error: CreateTemplate(), Empty: CreateTemplate());
        var loader = new TemplatedTaskLoader
        {
            ResultControlTemplate = templates.Result,
            LoadingControlTemplate = templates.Loading,
            ErrorControlTemplate = templates.Error,
            EmptyControlTemplate = templates.Empty,
        };

        return (loader, templates);
    }
}
