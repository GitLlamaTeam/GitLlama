using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitLlama.Core;
using GitLlama.Desktop.ViewModels;

namespace GitLlama.Desktop.Views;

public partial class HistoryView : UserControl
{
    private MainWindowViewModel? _historyWorkspace;
    private bool _settingHistoryColumnDefaults;
    private bool _historyColumnsResized;

    public ColumnDefinitions HistoryColumns => this.FindControl<Grid>("HistoryColumnHeader")!.ColumnDefinitions;

    public HistoryView()
    {
        AvaloniaXamlLoader.Load(this);
        this.FindControl<Grid>("HistoryColumnHeader")!.SizeChanged += (_, _) => UpdateHistoryColumnDefaults();
        foreach (var column in HistoryColumns)
        {
            column.PropertyChanged += (_, e) =>
            {
                if (e.Property == ColumnDefinition.WidthProperty && !_settingHistoryColumnDefaults)
                {
                    _historyColumnsResized = true;
                }
            };
        }
        DataContextChanged += (_, _) => ConnectHistoryNavigation();
        AttachedToVisualTree += (_, _) => ConnectHistoryNavigation();
        DetachedFromVisualTree += (_, _) =>
        {
            if (_historyWorkspace is not null)
            {
                _historyWorkspace.PropertyChanged -= HistoryNavigationChanged;
            }
        };
    }

    private void ConnectHistoryNavigation()
    {
        if (_historyWorkspace is not null)
        {
            _historyWorkspace.PropertyChanged -= HistoryNavigationChanged;
        }

        _historyWorkspace = DataContext as MainWindowViewModel;
        if (_historyWorkspace is not null)
        {
            _historyWorkspace.PropertyChanged += HistoryNavigationChanged;
        }

        UpdateHistoryColumnDefaults();
        ScrollToHistorySelection();
    }

    private void HistoryNavigationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.HistoryRevealRevision))
        {
            ScrollToHistorySelection();
        }
        else if (e.PropertyName == nameof(MainWindowViewModel.HistoryGraphWidth))
        {
            UpdateHistoryColumnDefaults();
        }
    }

    private void UpdateHistoryColumnDefaults()
    {
        var header = this.FindControl<Grid>("HistoryColumnHeader")!;
        if (_historyColumnsResized || header.Bounds.Width <= 0)
        {
            return;
        }

        _settingHistoryColumnDefaults = true;
        try
        {
            var graph = _historyWorkspace?.HistoryGraphWidth ?? 84;
            HistoryColumns[0].Width = new Avalonia.Controls.GridLength(graph, GridUnitType.Star);
            HistoryColumns[1].Width = new Avalonia.Controls.GridLength(Math.Max(80, header.Bounds.Width - graph - 155 - 112), GridUnitType.Star);
        }
        finally
        {
            _settingHistoryColumnDefaults = false;
        }
    }

    private void ScrollToHistorySelection() =>
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                if (_historyWorkspace?.SelectedHistoryRow is { } row)
                {
                    this.FindControl<ListBox>("HistoryList")?.ScrollIntoView(row);
                }
            },
            Avalonia.Threading.DispatcherPriority.Loaded
        );

    private void ClearSearch_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.HistorySearch = vm.HistoryAuthorFilter = "";
            vm.HistorySince = vm.HistoryUntil = null;
        }
    }

    private void OpenFolder_Click(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this) as MainWindow)?.OpenRepositoryFolder();
}

public partial class NavigationView : UserControl
{
    public NavigationView()
    {
        AvaloniaXamlLoader.Load(this);
        InitializePullRequestNavigation();
        foreach (var category in this.GetLogicalDescendants().OfType<Expander>()
                     .Where(expander => expander.Classes.Contains("navigation")).ToArray())
        {
            if (category.Content is not Control content)
                continue;
            var maximum = double.IsFinite(content.MaxHeight) ? content.MaxHeight : 260;
            category.Content = null;
            category.Content = new ResizableCategoryPanel(content, maximum);
            if (category.GetLogicalParent() is Border frame)
            {
                // Expanded categories use the resize grip's divider; collapsed ones keep their border.
                void UpdateDivider() => frame.BorderThickness =
                    category.IsExpanded ? new Avalonia.Thickness(0) : new Avalonia.Thickness(0, 0, 0, 1);
                UpdateDivider();
                category.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Expander.IsExpandedProperty)
                        UpdateDivider();
                };
            }
        }
    }

    private void OpenFolder_Click(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this) as MainWindow)?.OpenRepositoryFolder();

    private void PullRequests_Click(object? sender, RoutedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.DockDocument?.Invoke("Pull Requests");

    private void Issues_Click(object? sender, RoutedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.DockDocument?.Invoke("Issues");

    private void Worktrees_Click(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this) as MainWindow)?.ShowDocument("Worktrees");

    private void Tags_Click(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this) as MainWindow)?.ShowDocument("Tags");

    private void Branches_Click(object? sender, RoutedEventArgs e) =>
        (TopLevel.GetTopLevel(this) as MainWindow)?.ShowDocument("Branches");

    private void Repository_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Clearing a filtered list must not close the active repository.
        if (DataContext is MainWindowViewModel vm && e.AddedItems.OfType<RepositoryInfo>().FirstOrDefault() is { } repo)
        {
            vm.SelectedRepository = repo;
        }
    }

    private void Branch_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && e.AddedItems.OfType<string>().FirstOrDefault() is { } branch)
        {
            vm.SelectedBranchLine = branch;
        }
    }
}

public partial class InspectorView : UserControl
{
    public InspectorView() => AvaloniaXamlLoader.Load(this);

    private bool _updatingFileSelection;
    private long _workingSelectionRevision;
    private void StagedFile_SelectionChanged(object? sender, SelectionChangedEventArgs e) => SelectWorkingFile(e, true);

    private void UnstagedFile_SelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        SelectWorkingFile(e, false);

    private void SelectWorkingFile(SelectionChangedEventArgs e, bool staged)
    {
        if (DataContext is MainWindowViewModel vm && !vm.IsUpdatingContextSnapshot && !_updatingFileSelection)
        {
            var revision = ++_workingSelectionRevision;
            var active = e.AddedItems.OfType<WorkingFileRow>().LastOrDefault();
            // Another inspector can share SelectedItems. Wait until Avalonia has finished
            // notifying every selection model before changing the other list's selection.
            Dispatcher.UIThread.Post(() =>
            {
                if (revision != _workingSelectionRevision || DataContext != vm || vm.IsUpdatingContextSnapshot)
                    return;
                _updatingFileSelection = true;
                try { vm.ActivateWorkingFileSelection(staged, active); }
                finally { _updatingFileSelection = false; }
            });
        }
    }

    private void CommitFile_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && !vm.IsUpdatingContextSnapshot && !_updatingFileSelection)
        {
            _updatingFileSelection = true;
            try { vm.ActivateCommitFileSelection(e.AddedItems.OfType<HistoryFileRow>().LastOrDefault()); }
            finally { _updatingFileSelection = false; }
        }
    }

    private void WorkingFileContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        if (sender is not ListBox list || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        var file =
            (e.Source as Control)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext
                as WorkingFileRow
            ?? list.SelectedItem as WorkingFileRow;
        if (file is null)
        {
            return;
        }

        if (list.SelectedItems?.Count > 1 && list.SelectedItems.Contains(file))
        {
            var staged = ReferenceEquals(list.ItemsSource, vm.StagedFiles);
            var action = new MenuItem { Header = staged ? vm.InspectorUnstageLabel : vm.InspectorStageLabel };
            action.Click += async (_, _) => await (staged ? vm.UnstageInspectorFilesCommand : vm.StageInspectorFilesCommand).ExecuteAsync(null);
            var discard = new MenuItem { Header = vm.InspectorDiscardLabel, Foreground = Avalonia.Media.Brush.Parse("#F28B93"), IsEnabled = vm.CanDiscardAllChanges };
            discard.Click += DiscardAll_Click;
            list.ContextMenu = new ContextMenu { ItemsSource = new[] { action, discard } };
            list.ContextMenu.Open(list);
            e.Handled = true;
            return;
        }

        list.ContextMenu = new ContextMenu
        {
            ItemsSource = WorkingFileMenu.Items(
                this,
                vm,
                file,
                inStagedList: ReferenceEquals(list.ItemsSource, vm.StagedFiles)
            ),
        };
        list.ContextMenu.Open(list);
        e.Handled = true;
    }

    private async void StageCheckbox_Click(object? sender, RoutedEventArgs e)
    {
        if (
            DataContext is not MainWindowViewModel vm
            || sender is not CheckBox { DataContext: WorkingFileRow file } checkbox
        )
        {
            return;
        }

        var unstage = checkbox.Tag as string == "unstage";
        checkbox.IsChecked = unstage;
        await vm.SetFileStagedAsync(file, !unstage);

        vm.ReviewStagedPatch = !unstage;
        vm.SelectedWorkingFile = vm.WorkingFiles.FirstOrDefault(row => row.Path == file.Path);
        e.Handled = true;
    }
}

public partial class InspectorView : UserControl
{
    private async void AbortPullRebase_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel vm && vm.SelectedRepository is { } repo
            && TopLevel.GetTopLevel(this) is Window owner
            && await ConfirmDialog.ShowAsync(owner, "Abort the rebase?",
                "Return to the branch state before the rebase and discard conflict-resolution edits?",
                "Abort rebase", "Cancel", destructive: true) && vm.SelectedRepository == repo)
        {
            await vm.AbortPullRebaseCommand.ExecuteAsync(null);
        }
    }

    private async void AbortMerge_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || TopLevel.GetTopLevel(this) is not Window owner)
        {
            return;
        }

        var confirmed = await ConfirmDialog.ShowAsync(
            owner,
            "Abort the merge?",
            $"{vm.CurrentBranch} goes back to how it was before the merge. Every uncommitted change is discarded, "
                + "including conflicts you've already resolved. This can't be undone.",
            "Yes, abort merge",
            "No",
            destructive: true
        );
        if (confirmed)
        {
            await vm.AbortMergeCommand.ExecuteAsync(null);
        }
    }

    private async void ExportPatch_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || TopLevel.GetTopLevel(this) is not { } window)
        {
            return;
        }

        try
        {
            var file = await window.StorageProvider.SaveFilePickerAsync(
                new FilePickerSaveOptions
                {
                    Title = "Export selected file patch",
                    SuggestedFileName = "changes.patch",
                    FileTypeChoices = [new FilePickerFileType("Git patch") { Patterns = ["*.patch"] }],
                }
            );
            if (file is null)
            {
                return;
            }

            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false));
            await writer.WriteAsync(vm.ReviewStagedPatch ? vm.StagedDiffText : vm.UnstagedDiffText);
            vm.Status = "Patch exported.";
        }
        catch (Exception exception)
        {
            vm.Status = exception.Message;
        }
    }
}
