using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Maui.Controls;
using Sharpnado.Tasks;
using Sharpnado.TaskLoaderView;
using Xunit;

namespace Sharpnado.TaskLoaderView.Tests;

[Collection(Sharpnado.Maui.TaskLoaderView.Tests.NotifierTestCollection.Name)]
public class TaskLoaderCommandAndCompositeTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [Fact]
    public void CanExecute_predicate_initializes_and_updates_CanBeExecuted_and_events()
    {
        var canExecute = false;
        var command = new TaskLoaderCommand(() => Task.CompletedTask, _ => canExecute);
        var propertyChanges = new List<string?>();
        var canExecuteChanged = 0;
        command.PropertyChanged += (_, args) => propertyChanges.Add(args.PropertyName);
        command.CanExecuteChanged += (_, _) => canExecuteChanged++;

        Assert.False(command.CanBeExecuted);
        Assert.False(command.CanExecute(null));
        Assert.False(command.CanExecute("parameter"));

        canExecute = true;
        command.RaiseCanExecuteChanged();
        command.RaiseCanExecuteChanged();

        Assert.True(command.CanBeExecuted);
        Assert.Equal(2, canExecuteChanged);
        Assert.Equal(new[] { nameof(TaskLoaderCommandBase.CanBeExecuted) }, propertyChanges);
    }

    [Fact]
    public async Task Execute_ignores_custom_CanExecute_for_dispatch_but_keeps_reentrancy_guard()
    {
        var deniedTask = NewTaskSource();
        var deniedCalls = 0;
        var deniedCommand = new TaskLoaderCommand(
            () =>
            {
                deniedCalls++;
                return deniedTask.Task;
            },
            _ => false);

        Assert.False(deniedCommand.CanExecute(null));
        deniedCommand.Execute(null);
        var deniedMonitor = deniedCommand.Notifier.CurrentLoadingTask!;
        Assert.Equal(1, deniedCalls);

        deniedTask.SetResult();
        await deniedMonitor.TaskCompleted.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => !deniedCommand.IsExecuting);

        var allowedTask = NewTaskSource();
        var allowedCalls = 0;
        var allowedCommand = new TaskLoaderCommand(
            () =>
            {
                allowedCalls++;
                return allowedTask.Task;
            },
            _ => true);

        Assert.True(allowedCommand.CanExecute(null));
        allowedCommand.Execute(null);
        var allowedMonitor = allowedCommand.Notifier.CurrentLoadingTask!;
        Assert.True(allowedCommand.CanExecute(null));

        allowedCommand.Execute("reentrant");
        Assert.Equal(1, allowedCalls);

        allowedTask.SetResult();
        await allowedMonitor.TaskCompleted.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => !allowedCommand.IsExecuting);

        Assert.Equal(1, deniedCalls);
        Assert.Equal(1, allowedCalls);
    }

    [Fact]
    public async Task Execute_rejects_reentrancy_and_default_CanExecute_tracks_execution()
    {
        var taskSource = NewTaskSource();
        var sourceCalls = 0;
        var command = new TaskLoaderCommand(
            () =>
            {
                sourceCalls++;
                return taskSource.Task;
            });

        command.Execute(null);
        var currentTask = command.Notifier.CurrentLoadingTask!;

        Assert.True(command.IsExecuting);
        Assert.False(command.CanExecute(null));

        command.Execute("ignored while running");
        Assert.Equal(1, sourceCalls);

        taskSource.SetResult();
        await currentTask.TaskCompleted.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => !command.IsExecuting);

        Assert.True(command.CanExecute(null));
        Assert.Equal(1, sourceCalls);
    }

    [Fact]
    public async Task Auto_raise_defaults_differ_for_non_generic_and_generic_commands()
    {
        var plainTask = NewTaskSource();
        var plainCommand = new TaskLoaderCommand(() => plainTask.Task);
        var plainChanges = 0;
        plainCommand.CanExecuteChanged += (_, _) => plainChanges++;
        plainCommand.Execute(null);
        var plainMonitor = plainCommand.Notifier.CurrentLoadingTask!;
        plainTask.SetResult();
        await plainMonitor.TaskCompleted.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => !plainCommand.IsExecuting);

        var parameterTask = NewTaskSource();
        var parameterCommand = new TaskLoaderCommand<int>(_ => parameterTask.Task);
        var parameterChanges = 0;
        parameterCommand.CanExecuteChanged += (_, _) => parameterChanges++;
        parameterCommand.Execute(4);
        var parameterMonitor = parameterCommand.Notifier.CurrentLoadingTask!;
        parameterTask.SetResult();
        await parameterMonitor.TaskCompleted.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => !parameterCommand.IsExecuting);

        var resultTask = NewTaskSource<int>();
        var resultCommand = new TaskLoaderCommand<string, int>(_ => resultTask.Task);
        var resultChanges = 0;
        resultCommand.CanExecuteChanged += (_, _) => resultChanges++;
        resultCommand.Execute("item");
        var resultMonitor = resultCommand.Notifier.CurrentLoadingTask!;
        resultTask.SetResult(9);
        await resultMonitor.TaskCompleted.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => !resultCommand.IsExecuting);

        Assert.Equal(0, plainChanges);
        Assert.Equal(2, parameterChanges);
        Assert.Equal(2, resultChanges);
        Assert.Equal(9, resultCommand.Notifier.Result);
    }

    [Fact]
    public async Task Command_flavors_pass_parameters_and_generic_results()
    {
        var plainTask = NewTaskSource();
        var plainCalls = 0;
        var plainCommand = new TaskLoaderCommand(
            () =>
            {
                plainCalls++;
                return plainTask.Task;
            });
        Assert.True(plainCommand.CanExecute("parameter is not forwarded to a parameterless source"));
        plainCommand.Execute("parameter is not forwarded to a parameterless source");
        var plainMonitor = plainCommand.Notifier.CurrentLoadingTask!;
        plainTask.SetResult();
        await plainMonitor.TaskCompleted.WaitAsync(TestTimeout);

        var receivedParameter = string.Empty;
        var parameterTask = NewTaskSource();
        var parameterCommand = new TaskLoaderCommand<string>(
            parameter =>
            {
                receivedParameter = parameter;
                return parameterTask.Task;
            });
        parameterCommand.Execute("typed parameter");
        var parameterMonitor = parameterCommand.Notifier.CurrentLoadingTask!;
        parameterTask.SetResult();
        await parameterMonitor.TaskCompleted.WaitAsync(TestTimeout);

        var receivedResultParameter = string.Empty;
        var resultTask = NewTaskSource<int>();
        var resultCommand = new TaskLoaderCommand<string, int>(
            parameter =>
            {
                receivedResultParameter = parameter;
                return resultTask.Task;
            });
        resultCommand.Execute("result parameter");
        var resultMonitor = resultCommand.Notifier.CurrentLoadingTask!;
        resultTask.SetResult(42);
        await resultMonitor.TaskCompleted.WaitAsync(TestTimeout);

        Assert.Equal(1, plainCalls);
        Assert.Equal("typed parameter", receivedParameter);
        Assert.Equal("result parameter", receivedResultParameter);
        Assert.Equal(42, resultCommand.Notifier.Result);
    }

    [Fact]
    public async Task Faulted_command_finishes_and_exposes_fault_on_its_notifier()
    {
        var taskSource = NewTaskSource();
        var command = new TaskLoaderCommand(() => taskSource.Task);
        var expectedError = new InvalidOperationException("expected failure");

        command.Execute(null);
        var monitor = command.Notifier.CurrentLoadingTask!;
        taskSource.SetException(expectedError);

        await monitor.TaskCompleted.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => !command.IsExecuting);

        Assert.True(command.Notifier.IsFaulted);
        Assert.Same(expectedError, command.Notifier.Error);
        Assert.True(command.Notifier.ShowError);
        Assert.False(command.Notifier.ShowErrorNotification);
    }

    [Fact]
    public async Task Canceled_command_completes_without_fault_when_cancellation_is_not_considered_faulted()
    {
        var original = TaskMonitorConfiguration.ConsiderCanceledAsFaulted;
        TaskMonitorConfiguration.ConsiderCanceledAsFaulted = false;
        try
        {
            var taskSource = NewTaskSource();
            var command = new TaskLoaderCommand(() => taskSource.Task);

            command.Execute(null);
            var monitor = command.Notifier.CurrentLoadingTask!;

            Assert.True(command.IsExecuting);
            Assert.False(command.CanExecute(null));

            taskSource.SetCanceled();
            await monitor.TaskCompleted.WaitAsync(TestTimeout);
            await WaitUntilAsync(() => !command.IsExecuting);

            Assert.False(command.IsExecuting);
            Assert.True(command.CanExecute(null));
            Assert.True(command.Notifier.IsCanceled);
            Assert.False(command.Notifier.IsFaulted);
            Assert.Null(command.Notifier.Error);
        }
        finally
        {
            TaskMonitorConfiguration.ConsiderCanceledAsFaulted = original;
        }
    }

    [Fact]
    public async Task Notifier_overload_cancels_stale_callbacks_and_commands_remain_usable()
    {
        var firstTask = NewTaskSource();
        var secondTask = NewTaskSource();
        var reloadTask = NewTaskSource();
        var refreshTask = NewTaskSource();
        var taskSources = new Queue<TaskCompletionSource>([firstTask, secondTask, reloadTask, refreshTask]);
        var refreshValues = new List<bool>();
        var notifier = new TaskLoaderNotifier(
            isRefreshing =>
            {
                refreshValues.Add(isRefreshing);
                return taskSources.Dequeue().Task;
            });

        notifier.Load();
        var firstMonitor = notifier.CurrentLoadingTask!;
        notifier.Load(isRefreshing: true);
        var secondMonitor = notifier.CurrentLoadingTask!;

        Assert.NotSame(firstMonitor, secondMonitor);
        Assert.True(notifier.ShowRefresher);

        firstTask.SetResult();
        await firstMonitor.TaskCompleted.WaitAsync(TestTimeout);
        Assert.True(notifier.ShowRefresher);

        secondTask.SetResult();
        await secondMonitor.TaskCompleted.WaitAsync(TestTimeout);
        Assert.False(notifier.ShowRefresher);

        Assert.NotNull(notifier.ResetCommand);
        Assert.NotNull(notifier.ReloadCommand);
        Assert.NotNull(notifier.RefreshCommand);
        notifier.ResetCommand.Execute(null);
        Assert.True(notifier.IsNotStarted);
        Assert.Same(TaskMonitor.NotStartedTask, notifier.CurrentLoadingTask);

        notifier.ReloadCommand.Execute(null);
        var reloadMonitor = notifier.CurrentLoadingTask!;
        Assert.False(notifier.ShowRefresher);
        reloadTask.SetResult();
        await reloadMonitor.TaskCompleted.WaitAsync(TestTimeout);

        notifier.RefreshCommand.Execute(null);
        var refreshMonitor = notifier.CurrentLoadingTask!;
        Assert.True(notifier.ShowRefresher);
        refreshTask.SetResult();
        await refreshMonitor.TaskCompleted.WaitAsync(TestTimeout);

        Assert.Equal(new[] { false, true, false, true }, refreshValues);
    }

    [Fact]
    public async Task Command_notifier_reload_and_refresh_reuse_the_last_typed_parameter()
    {
        var initialTask = NewTaskSource();
        var reloadTask = NewTaskSource();
        var refreshTask = NewTaskSource();
        var taskSources = new Queue<TaskCompletionSource>([initialTask, reloadTask, refreshTask]);
        var receivedParameters = new List<string>();
        var command = new TaskLoaderCommand<string>(
            parameter =>
            {
                receivedParameters.Add(parameter);
                return taskSources.Dequeue().Task;
            });

        command.Execute("remembered");
        var initialMonitor = command.Notifier.CurrentLoadingTask!;
        initialTask.SetResult();
        await initialMonitor.TaskCompleted.WaitAsync(TestTimeout);
        await WaitUntilAsync(() => !command.IsExecuting);

        command.Notifier.ReloadCommand.Execute(null);
        var reloadMonitor = command.Notifier.CurrentLoadingTask!;
        reloadTask.SetResult();
        await reloadMonitor.TaskCompleted.WaitAsync(TestTimeout);

        command.Notifier.RefreshCommand.Execute(null);
        var refreshMonitor = command.Notifier.CurrentLoadingTask!;
        Assert.True(command.Notifier.ShowRefresher);
        refreshTask.SetResult();
        await refreshMonitor.TaskCompleted.WaitAsync(TestTimeout);

        Assert.Equal(new[] { "remembered", "remembered", "remembered" }, receivedParameters);
    }

    [Fact]
    public void RaiseCanExecuteChanged_posts_to_the_captured_synchronization_context()
    {
        var originalContext = SynchronizationContext.Current;
        var capturedContext = new RecordingSynchronizationContext();
        TaskLoaderCommand command;
        try
        {
            SynchronizationContext.SetSynchronizationContext(capturedContext);
            command = new TaskLoaderCommand(() => Task.CompletedTask);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(originalContext);
        }

        var eventCount = 0;
        command.CanExecuteChanged += (_, _) => eventCount++;

        command.RaiseCanExecuteChanged();

        Assert.Equal(1, capturedContext.PostedCount);
        Assert.Equal(0, eventCount);

        capturedContext.RunPostedCallbacks();
        Assert.Equal(1, eventCount);
    }

    [Fact]
    public void Not_started_notifiers_use_the_TaskMonitor_sentinel()
    {
        var plainNotifier = new TaskLoaderNotifier();
        var genericNotifier = new TaskLoaderNotifier<int>();
        var viewNotifier = new NotStartedTaskLoaderNotifier();

        Assert.True(plainNotifier.IsNotStarted);
        Assert.Same(TaskMonitor.NotStartedTask, plainNotifier.CurrentLoadingTask);
        Assert.True(genericNotifier.IsNotStarted);
        Assert.Same(TaskMonitor<int>.NotStartedTask, genericNotifier.CurrentLoadingTask);
        Assert.True(viewNotifier.IsNotStarted);
        Assert.Same(TaskMonitor.NotStartedTask, viewNotifier.CurrentLoadingTask);
        Assert.True(viewNotifier.IsNotCompleted);
    }

    [Fact]
    public async Task Composite_aggregates_all_and_any_child_task_states()
    {
        var firstTask = NewTaskSource<List<int>>();
        var secondTask = NewTaskSource<List<int>>();
        var first = new TaskLoaderNotifier<List<int>>(_ => firstTask.Task);
        var second = new TaskLoaderNotifier<List<int>>(_ => secondTask.Task);
        var composite = new CompositeTaskLoaderNotifier(first, second);

        Assert.True(composite.IsNotStarted);
        Assert.Equal(new[] { first, second }.All(loader => loader.IsCompleted), composite.IsCompleted);

        composite.Load();
        var firstMonitor = first.CurrentLoadingTask!;
        var secondMonitor = second.CurrentLoadingTask!;

        Assert.False(composite.IsNotStarted);
        Assert.True(composite.IsNotCompleted);
        Assert.False(composite.IsCompleted);
        Assert.False(composite.IsSuccessfullyCompleted);
        Assert.True(composite.IsRunningOrSuccessfullyCompleted);
        Assert.True(composite.ShowLoader);

        firstTask.SetResult([1]);
        await firstMonitor.TaskCompleted.WaitAsync(TestTimeout);

        Assert.False(composite.IsCompleted);
        Assert.True(composite.IsNotCompleted);
        Assert.False(composite.ShowResult);

        secondTask.SetResult([2]);
        await secondMonitor.TaskCompleted.WaitAsync(TestTimeout);

        Assert.True(composite.IsCompleted);
        Assert.False(composite.IsNotCompleted);
        Assert.True(composite.IsSuccessfullyCompleted);
        Assert.True(composite.IsRunningOrSuccessfullyCompleted);
        Assert.True(composite.ShowResult);
    }

    [Fact]
    public async Task Composite_aggregates_canceled_and_faulted_children_with_any_semantics()
    {
        var canceledTask = NewTaskSource();
        var faultedTask = NewTaskSource();
        var canceled = new TaskLoaderNotifier(_ => canceledTask.Task);
        var faulted = new TaskLoaderNotifier(_ => faultedTask.Task);
        var composite = new CompositeTaskLoaderNotifier(canceled, faulted);

        composite.Load();
        var canceledMonitor = canceled.CurrentLoadingTask!;
        var faultedMonitor = faulted.CurrentLoadingTask!;
        canceledTask.SetCanceled();
        faultedTask.SetException(new InvalidOperationException("composite failure"));

        await Task.WhenAll(canceledMonitor.TaskCompleted, faultedMonitor.TaskCompleted).WaitAsync(TestTimeout);

        Assert.True(composite.IsCompleted);
        Assert.False(composite.IsNotCompleted);
        Assert.False(composite.IsSuccessfullyCompleted);
        Assert.True(composite.IsCanceled);
        Assert.True(composite.IsFaulted);
    }

    [Theory]
    [InlineData(ShowRefresherFromChildrenStrategy.Never, true)]
    [InlineData(ShowRefresherFromChildrenStrategy.WhenAny, true)]
    [InlineData(ShowRefresherFromChildrenStrategy.WhenAll, false)]
    public void Composite_refresher_strategy_uses_child_loader_state(
        ShowRefresherFromChildrenStrategy strategy,
        bool expectedCompositeLoader)
    {
        var first = new TaskLoaderNotifier();
        var second = new TaskLoaderNotifier();
        var composite = new CompositeTaskLoaderNotifier(strategy, first, second);

        first.ShowLoader = true;
        first.ShowRefresher = true;

        Assert.Equal(expectedCompositeLoader, composite.ShowLoader);
        Assert.False(composite.ShowRefresher);
    }

    [Fact]
    public async Task Composite_load_passes_refresh_mode_and_hides_refresher_when_children_finish()
    {
        var firstTask = NewTaskSource();
        var secondTask = NewTaskSource();
        var refreshValues = new List<bool>();
        var first = new TaskLoaderNotifier(isRefreshing =>
        {
            refreshValues.Add(isRefreshing);
            return firstTask.Task;
        });
        var second = new TaskLoaderNotifier(isRefreshing =>
        {
            refreshValues.Add(isRefreshing);
            return secondTask.Task;
        });
        var composite = new CompositeTaskLoaderNotifier(
            ShowRefresherFromChildrenStrategy.WhenAny,
            first,
            second);

        composite.Load(isRefreshing: true);
        var firstMonitor = first.CurrentLoadingTask!;
        var secondMonitor = second.CurrentLoadingTask!;

        Assert.Equal(new[] { true, true }, refreshValues);
        Assert.True(composite.ShowRefresher);
        Assert.False(composite.ShowLoader);

        firstTask.SetResult();
        secondTask.SetResult();
        await Task.WhenAll(firstMonitor.TaskCompleted, secondMonitor.TaskCompleted).WaitAsync(TestTimeout);
        await WaitUntilAsync(() => !composite.ShowRefresher);
    }

    [Fact]
    public async Task Composite_load_clears_display_error_state_and_empty_composite_uses_empty_aggregates()
    {
        var childTask = NewTaskSource();
        var child = new TaskLoaderNotifier(_ => childTask.Task);
        var composite = new CompositeTaskLoaderNotifier(child);
        composite.Error = new InvalidOperationException("stale");
        composite.ShowError = true;
        composite.ShowErrorNotification = true;
        composite.ShowResult = true;
        composite.ShowEmptyState = true;

        composite.Load();
        var childMonitor = child.CurrentLoadingTask!;

        Assert.Null(composite.Error);
        Assert.False(composite.ShowError);
        Assert.False(composite.ShowErrorNotification);
        Assert.False(composite.ShowResult);
        Assert.False(composite.ShowEmptyState);
        Assert.True(composite.ShowLoader);

        childTask.SetResult();
        await childMonitor.TaskCompleted.WaitAsync(TestTimeout);

        var empty = CompositeTaskLoaderNotifier.ForCommands().Build();
        Assert.True(empty.IsCompleted);
        Assert.True(empty.IsNotStarted);
        Assert.False(empty.IsNotCompleted);
        Assert.True(empty.IsSuccessfullyCompleted);
        Assert.False(empty.IsCanceled);
        Assert.False(empty.IsFaulted);

        empty.Load();
        Assert.True(empty.ShowLoader);
        Assert.True(empty.IsRunningOrSuccessfullyCompleted);
        Assert.Null(empty.CurrentLoadingTask);

        Assert.NotNull(empty.ResetCommand);
        Assert.True(empty.ResetCommand.CanExecute(null));
        Assert.NotNull(empty.ReloadCommand);
        Assert.NotNull(empty.RefreshCommand);
        // Reset executes its own ResetCommand, which targets Reset again; don't invoke it here.
    }

    [Fact]
    public void Composite_reset_clears_children_and_state_before_the_reset_command_recursion()
    {
        var firstChild = new TaskLoaderNotifier();
        var secondChild = new TaskLoaderNotifier();
        var firstChildResetNotifications = 0;
        var secondChildResetNotifications = 0;
        firstChild.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ITaskLoaderNotifier.IsNotStarted))
            {
                firstChildResetNotifications++;
            }
        };
        secondChild.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(ITaskLoaderNotifier.IsNotStarted))
            {
                secondChildResetNotifications++;
            }
        };

        var composite = new CompositeTaskLoaderNotifier(firstChild, secondChild);
        firstChild.Error = new InvalidOperationException("first child error");
        firstChild.IsRunningOrSuccessfullyCompleted = true;
        firstChild.ShowLoader = true;
        firstChild.ShowRefresher = true;
        firstChild.ShowResult = true;
        firstChild.ShowEmptyState = true;
        firstChild.ShowError = true;
        firstChild.ShowErrorNotification = true;
        secondChild.Error = new InvalidOperationException("second child error");
        secondChild.IsRunningOrSuccessfullyCompleted = true;
        secondChild.ShowLoader = true;
        secondChild.ShowRefresher = true;
        secondChild.ShowResult = true;
        secondChild.ShowEmptyState = true;
        secondChild.ShowError = true;
        secondChild.ShowErrorNotification = true;

        composite.IsRunningOrSuccessfullyCompleted = true;
        composite.ShowLoader = true;
        composite.ShowRefresher = true;
        composite.ShowResult = true;
        composite.ShowEmptyState = true;
        composite.ShowError = true;
        composite.ShowErrorNotification = true;
        composite.ShowLastError = true;
        composite.Error = new InvalidOperationException("composite error");
        composite.LastError = new InvalidOperationException("last error");

        var sentinel = new InvalidOperationException("stop before recursive ResetCommand");
        var resetPreludeCompleted = false;
        composite.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(CompositeTaskLoaderNotifier.IsCompleted))
            {
                resetPreludeCompleted = true;
                throw sentinel;
            }
        };

        var thrown = Assert.Throws<InvalidOperationException>(() => composite.Reset());

        Assert.Same(sentinel, thrown);
        Assert.True(resetPreludeCompleted);
        Assert.True(firstChild.IsNotStarted);
        Assert.True(secondChild.IsNotStarted);
        Assert.Null(firstChild.Error);
        Assert.Null(secondChild.Error);
        Assert.True(firstChildResetNotifications > 0);
        Assert.True(secondChildResetNotifications > 0);
        Assert.False(composite.IsRunningOrSuccessfullyCompleted);
        Assert.False(composite.ShowError);
        Assert.False(composite.ShowErrorNotification);
        Assert.False(composite.ShowResult);
        Assert.False(composite.ShowEmptyState);
        Assert.False(composite.ShowLoader);
        Assert.False(composite.ShowRefresher);
        Assert.True(composite.ShowLastError);
        Assert.Null(composite.Error);
        Assert.Null(composite.LastError);
    }

    [Fact]
    public async Task Composite_overload_reloads_children_and_OnTaskOverloaded_does_not_cancel_them()
    {
        var firstTask = NewTaskSource();
        var secondTask = NewTaskSource();
        var calls = 0;
        var child = new TaskLoaderNotifier(_ => (++calls == 1 ? firstTask : secondTask).Task);
        var composite = new CompositeTaskLoaderNotifier(child);

        composite.Load();
        var firstMonitor = child.CurrentLoadingTask!;
        composite.OnTaskOverloaded();
        Assert.Same(firstMonitor, child.CurrentLoadingTask);

        composite.Load();
        var secondMonitor = child.CurrentLoadingTask!;
        Assert.NotSame(firstMonitor, secondMonitor);

        firstTask.SetResult();
        await firstMonitor.TaskCompleted.WaitAsync(TestTimeout);
        Assert.Same(secondMonitor, child.CurrentLoadingTask);

        secondTask.SetResult();
        await secondMonitor.TaskCompleted.WaitAsync(TestTimeout);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Builder_separates_main_loader_errors_from_command_errors()
    {
        var mainTask = NewTaskSource();
        var commandTask = NewTaskSource();
        var mainLoader = new TaskLoaderNotifier(_ => mainTask.Task);
        var command = new TaskLoaderCommand(() => Task.CompletedTask);
        command.Notifier.UpdateLoadingTaskSource(_ => commandTask.Task);
        var builder = CompositeTaskLoaderNotifier.ForCommands()
            .WithLoaders(mainLoader)
            .WithCommands(command);
        var composite = builder.Build();

        Assert.Same(builder, builder.WithLoaders(mainLoader));
        Assert.Same(builder, builder.WithCommands(command));
        Assert.Same(mainLoader, Assert.Single(builder.Loaders));
        Assert.Same(command, Assert.Single(builder.Commands));

        composite.Load();
        var mainMonitor = mainLoader.CurrentLoadingTask!;
        var commandMonitor = command.Notifier.CurrentLoadingTask!;
        var mainError = new InvalidOperationException("main failure");
        var commandError = new ArgumentException("command failure");

        mainTask.SetException(mainError);
        await mainMonitor.TaskCompleted.WaitAsync(TestTimeout);

        Assert.False(composite.ShowError);
        Assert.Same(mainError, composite.LastError);
        var mainAggregate = Assert.IsType<AggregateException>(composite.Error);
        Assert.Same(mainError, Assert.Single(mainAggregate.InnerExceptions));

        commandTask.SetException(commandError);
        await commandMonitor.TaskCompleted.WaitAsync(TestTimeout);

        Assert.True(composite.ShowError);
        Assert.True(composite.ShowLastError);
        Assert.Same(commandError, composite.LastError);
        var aggregate = Assert.IsType<AggregateException>(composite.Error);
        Assert.Equal(new Exception[] { mainError, commandError }, aggregate.InnerExceptions);
    }

    [Fact]
    public async Task Composite_includes_main_loader_errors_for_refresh_notifications()
    {
        var taskSource = NewTaskSource();
        var mainLoader = new TaskLoaderNotifier(_ => taskSource.Task);
        var composite = CompositeTaskLoaderNotifier.ForCommands()
            .WithLoaders(mainLoader)
            .Build();
        var expectedError = new InvalidOperationException("refresh failure");

        composite.Load(isRefreshing: true);
        var monitor = mainLoader.CurrentLoadingTask!;
        taskSource.SetException(expectedError);
        await monitor.TaskCompleted.WaitAsync(TestTimeout);

        Assert.False(composite.ShowError);
        Assert.True(composite.ShowErrorNotification);
        Assert.True(composite.ShowLastError);
        Assert.Same(expectedError, composite.LastError);
        Assert.Contains(expectedError, Assert.IsType<AggregateException>(composite.Error).InnerExceptions);
    }

    [Fact]
    public void TemplatedTaskLoader_tracks_notifier_state_without_applying_a_platform_template()
    {
        var loader = new TemplatedTaskLoader();
        var resultTemplate = new ControlTemplate(() => new ContentView());
        var loadingTemplate = new ControlTemplate(() => new ContentView());
        var errorTemplate = new ControlTemplate(() => new ContentView());
        loader.ResultControlTemplate = resultTemplate;
        loader.LoadingControlTemplate = loadingTemplate;
        loader.ErrorControlTemplate = errorTemplate;

        var firstNotifier = new TaskLoaderNotifier();
        loader.TaskLoaderNotifier = firstNotifier;
        firstNotifier.ShowResult = true;
        Assert.Same(resultTemplate, loader.ControlTemplate);

        var secondNotifier = new TaskLoaderNotifier();
        loader.TaskLoaderNotifier = secondNotifier;
        firstNotifier.ShowError = true;
        Assert.Same(resultTemplate, loader.ControlTemplate);

        secondNotifier.ShowLoader = true;
        Assert.Same(loadingTemplate, loader.ControlTemplate);
        secondNotifier.ShowError = true;
        Assert.Same(errorTemplate, loader.ControlTemplate);
    }

    private static TaskCompletionSource NewTaskSource()
    {
        return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static TaskCompletionSource<T> NewTaskSource<T>()
    {
        return new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TestTimeout);
        while (!condition())
        {
            await Task.Delay(1, timeout.Token);
        }
    }

    private sealed class RecordingSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _callbacks = new();

        public int PostedCount => _callbacks.Count;

        public override void Post(SendOrPostCallback callback, object? state)
        {
            _callbacks.Enqueue((callback, state));
        }

        public void RunPostedCallbacks()
        {
            while (_callbacks.TryDequeue(out var callback))
            {
                callback.Callback(callback.State);
            }
        }
    }
}
