using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Search;
using Microsoft.Win32;
using SqlDiff.Core;
using SqlDiff.Core.Models;

namespace SqlDiff.Desktop;

public partial class MainWindow : Window
{
    private readonly SqlDiffEngine _engine = new();
    private DiffResult? _lastResult;
    private long? _lastElapsedMs;
    private string? _oldFileName;
    private string? _newFileName;
    private bool _isSampleLoaded;

    public MainWindow()
    {
        InitializeComponent();
        ConfigureEditors();
        SyncTargetVersionUi();
        ApplyCurrentPreferencesToWindow();
    }

    private void SyncTargetVersionUi()
    {
        bool isLegacy = AppSettingsManager.CurrentTargetVersion == SqlServerVersion.SqlServer2012Or2014;
        RbSql2012.IsChecked = isLegacy;
        RbSql2016.IsChecked = !isLegacy;
        UpdateCreateOrAlterAvailability(isLegacy);
    }

    private void TargetSqlVersion_Changed(object sender, RoutedEventArgs e)
    {
        if (RbSql2012 is null || PanelCreateOrAlter is null)
            return;

        bool isLegacy = RbSql2012.IsChecked == true;
        AppSettingsManager.SetTargetVersion(isLegacy ? SqlServerVersion.SqlServer2012Or2014 : SqlServerVersion.SqlServer2016OrLater);
        UpdateCreateOrAlterAvailability(isLegacy);
    }

    private void UpdateCreateOrAlterAvailability(bool isLegacy)
    {
        PanelCreateOrAlter.IsEnabled = !isLegacy;
        PanelCreateOrAlter.Opacity = isLegacy ? 0.45 : 1.0;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        NativeWindowHelper.ApplyWindows11Frame(this, AppSettingsManager.CurrentTheme);
    }

    private void ConfigureEditors()
    {
        foreach (var editor in new[] { EditorOld, EditorNew, EditorMigration })
        {
            editor.Options.HighlightCurrentLine = true;
            editor.Options.ConvertTabsToSpaces = true;
            editor.Options.IndentationSize = 4;
            editor.Options.EnableHyperlinks = false;
            editor.Options.EnableEmailHyperlinks = false;
            SearchPanel.Install(editor);
        }

        EditorSelectedOld.Options.EnableHyperlinks = false;
        EditorSelectedNew.Options.EnableHyperlinks = false;
        ApplyEditorTheme();
    }

    private void ApplyEditorTheme()
    {
        var theme = AppSettingsManager.CurrentTheme;
        var highlighting = TSqlSyntaxHighlighter.GetHighlighting(theme);
        var currentLineBrush = TryFindResource("CurrentLineBg") as Brush ?? Brushes.Transparent;
        var selectionBrush = TryFindResource("SelectionBrushTheme") as Brush;
        var selectionFg = TryFindResource("SelectionTextTheme") as Brush;

        foreach (var editor in new[] { EditorOld, EditorNew, EditorMigration, EditorSelectedOld, EditorSelectedNew })
        {
            editor.SyntaxHighlighting = highlighting;
            editor.TextArea.TextView.CurrentLineBackground = currentLineBrush;
            editor.TextArea.TextView.CurrentLineBorder = new Pen(Brushes.Transparent, 0);
            if (selectionBrush is not null)
                editor.TextArea.SelectionBrush = selectionBrush;
            if (selectionFg is not null)
                editor.TextArea.SelectionForeground = selectionFg;
            editor.TextArea.SelectionCornerRadius = 2;
        }
    }

    private void ApplyCurrentPreferencesToWindow()
    {
        FlowDirection = AppSettingsManager.CurrentLanguage == AppLanguage.Arabic
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;

        NativeWindowHelper.ApplyWindows11Frame(this, AppSettingsManager.CurrentTheme);
        UpdateThemeButtonState();
        ApplyEditorTheme();
        RefreshLocalizedDynamicText();
    }

    private void UpdateThemeButtonState()
    {
        bool isDark = AppSettingsManager.CurrentTheme == AppTheme.Dark;
        LblThemeToggle.Text = AppSettingsManager.GetString(isDark ? "BtnThemeLightLabel" : "BtnThemeDarkLabel");
        IconThemeGlyph.Data = TryFindResource(isDark ? "IconSun" : "IconMoon") as Geometry;
    }

    private void RefreshLocalizedDynamicText()
    {
        // Update DataGrid column headers explicitly (not part of visual tree)
        ColType.Header = AppSettingsManager.GetString("ColType");
        ColCategory.Header = AppSettingsManager.GetString("ColCategory");
        ColSeverity.Header = AppSettingsManager.GetString("ColSeverity");
        ColObject.Header = AppSettingsManager.GetString("ColObject");
        ColDescription.Header = AppSettingsManager.GetString("ColDescription");

        ColWarnSeverity.Header = AppSettingsManager.GetString("ColSeverity");
        ColWarnSource.Header = AppSettingsManager.GetString("ColSourceObject");
        ColWarnMessage.Header = AppSettingsManager.GetString("ColMessage");

        LblOldTitle.Text = _oldFileName
            ?? (_isSampleLoaded ? AppSettingsManager.GetString("OldSampleTitle") : AppSettingsManager.GetString("OldDefaultTitle"));

        LblNewTitle.Text = _newFileName
            ?? (_isSampleLoaded ? AppSettingsManager.GetString("NewSampleTitle") : AppSettingsManager.GetString("NewDefaultTitle"));

        UpdateLineCounts();

        if (_lastResult is not null)
        {
            UpdateResultSummaryText(_lastResult, _lastElapsedMs ?? 0);
            RefreshSelectedChangeInspector();
        }
        else
        {
            TabBtnChanges.Content = AppSettingsManager.Format("TabChangesFmt", 0);
            TabBtnIssues.Content = AppSettingsManager.Format("TabWarningsFmt", 0);
            LblStatus.Text = AppSettingsManager.GetString("StatusReady");
            LblElapsed.Text = string.Empty;
        }
    }

    private void UpdateLineCounts()
    {
        int oldLines = EditorOld.Document.TextLength == 0 ? 0 : EditorOld.Document.LineCount;
        int newLines = EditorNew.Document.TextLength == 0 ? 0 : EditorNew.Document.LineCount;
        LblOldLines.Text = AppSettingsManager.Format("LinesCountFmt", oldLines);
        LblNewLines.Text = AppSettingsManager.Format("LinesCountFmt", newLines);
    }

    private void SetStatusDot(string resourceKey)
    {
        if (TryFindResource(resourceKey) is Brush brush)
            StatusDot.Fill = brush;
    }

    // Window Chrome Caption Handlers
    private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnMaximize_Click(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_StateChanged(object sender, EventArgs e)
    {
        bool maximized = WindowState == WindowState.Maximized;
        RootLayout.Margin = maximized ? new Thickness(7) : new Thickness(0);
        IconMaxRestore.Data = TryFindResource(maximized ? "IconRestore" : "IconMaximize") as Geometry;
    }

    // Options Drawer Toggle
    private void BtnOptionsToggle_Changed(object sender, RoutedEventArgs e)
    {
        bool isOpen = BtnOptionsToggle.IsChecked == true;
        OptionsDrawer.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;
        OptionsSpacerCol.Width = isOpen ? new GridLength(8) : new GridLength(0);
        OptionsPanelCol.Width = isOpen ? new GridLength(285) : new GridLength(0);
    }

    // Theme & Language Switchers
    private void BtnThemeToggle_Click(object sender, RoutedEventArgs e)
    {
        var next = AppSettingsManager.CurrentTheme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        AppSettingsManager.ApplyTheme(next);
        NativeWindowHelper.ApplyWindows11Frame(this, next);
        UpdateThemeButtonState();
        ApplyEditorTheme();
    }

    private void BtnLanguageToggle_Click(object sender, RoutedEventArgs e)
    {
        var next = AppSettingsManager.CurrentLanguage == AppLanguage.English ? AppLanguage.Arabic : AppLanguage.English;
        AppSettingsManager.ApplyLanguage(next);
        ApplyCurrentPreferencesToWindow();
    }

    private void BtnMoreMenu_Click(object sender, RoutedEventArgs e)
    {
        if (BtnMoreMenu.ContextMenu is { } menu)
        {
            menu.FlowDirection = FlowDirection;
            menu.PlacementTarget = BtnMoreMenu;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }
    }

    // Output View Tab Switching
    private void OutputTab_Changed(object sender, RoutedEventArgs e)
    {
        if (ViewMigrationSql is null || ViewChanges is null || ViewIssues is null)
            return;

        ViewMigrationSql.Visibility = TabBtnMigration.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ViewChanges.Visibility = TabBtnChanges.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        ViewIssues.Visibility = TabBtnIssues.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
    }

    // Category Filtering on Changes Grid
    private void ChangeFilter_Changed(object sender, RoutedEventArgs e) => ApplyChangeFilter();

    private void ApplyChangeFilter()
    {
        if (GridChanges is null || _lastResult is null)
            return;

        IEnumerable<DiffItem> items = _lastResult.Changes;

        if (FilterSchema.IsChecked == true)
        {
            items = items.Where(c => c.Category is DiffCategory.Schema or DiffCategory.UserDefinedType
                or DiffCategory.Sequence or DiffCategory.Table or DiffCategory.Column
                or DiffCategory.PrimaryKey or DiffCategory.UniqueConstraint or DiffCategory.ForeignKey
                or DiffCategory.CheckConstraint or DiffCategory.DefaultConstraint or DiffCategory.Index);
        }
        else if (FilterProgrammable.IsChecked == true)
        {
            items = items.Where(c => c.Category is DiffCategory.View or DiffCategory.Procedure
                or DiffCategory.Function or DiffCategory.Trigger);
        }
        else if (FilterData.IsChecked == true)
        {
            items = items.Where(c => c.Category == DiffCategory.Data);
        }
        else if (FilterDestructive.IsChecked == true)
        {
            items = items.Where(c => c.Severity is DiffSeverity.Destructive or DiffSeverity.Warning);
        }

        GridChanges.ItemsSource = items.ToList();
    }

    // Editor Empty State & Line Numbers Gutter Handling
    private void EditorOld_TextChanged(object? sender, EventArgs e) => SyncEditorEmptyState(EditorOld, EmptyOldOverlay);
    private void EditorNew_TextChanged(object? sender, EventArgs e) => SyncEditorEmptyState(EditorNew, EmptyNewOverlay);
    private void EditorOld_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => SyncEditorEmptyState(EditorOld, EmptyOldOverlay);
    private void EditorNew_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e) => SyncEditorEmptyState(EditorNew, EmptyNewOverlay);
    private void EmptyOldOverlay_Click(object sender, MouseButtonEventArgs e) => FocusEmptyEditor(EditorOld, EmptyOldOverlay);
    private void EmptyNewOverlay_Click(object sender, MouseButtonEventArgs e) => FocusEmptyEditor(EditorNew, EmptyNewOverlay);

    private void SyncEditorEmptyState(TextEditor editor, UIElement emptyOverlay)
    {
        bool hasText = editor.Document.TextLength > 0;
        bool active = hasText || editor.IsKeyboardFocusWithin;
        emptyOverlay.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        editor.ShowLineNumbers = active;
        UpdateLineCounts();
    }

    private static void FocusEmptyEditor(TextEditor editor, UIElement emptyOverlay)
    {
        emptyOverlay.Visibility = Visibility.Collapsed;
        editor.ShowLineNumbers = true;
        editor.Focus();
    }

    // Core Comparison
    private DiffOptions BuildOptions() => new()
    {
        TargetVersion = RbSql2012.IsChecked == true
            ? SqlServerVersion.SqlServer2012Or2014
            : SqlServerVersion.SqlServer2016OrLater,
        CommentOutDestructiveChanges = ChkSafeMode.IsChecked == true,
        WrapInTransaction = ChkTransaction.IsChecked == true,
        IncludeDataDiff = ChkIncludeData.IsChecked == true,
        IdempotentDataInserts = ChkIdempotentInserts.IsChecked == true,
        UseCreateOrAlter = ChkCreateOrAlter.IsChecked == true,
        IgnoreWhitespaceAndComments = ChkIgnoreWhitespace.IsChecked == true
    };

    private async void BtnCompare_Click(object sender, RoutedEventArgs e) => await RunComparisonAsync();

    private async Task RunComparisonAsync()
    {
        var oldSql = EditorOld.Text;
        var newSql = EditorNew.Text;

        if (string.IsNullOrWhiteSpace(oldSql) && string.IsNullOrWhiteSpace(newSql))
        {
            LblStatus.Text = AppSettingsManager.GetString("StatusEmptyScripts");
            return;
        }

        BtnCompare.IsEnabled = false;
        SetStatusDot("StatusDotWorking");
        LblStatus.Text = AppSettingsManager.GetString("StatusComparing");
        var options = BuildOptions();

        try
        {
            var sw = Stopwatch.StartNew();
            var result = await Task.Run(() => _engine.Compare(oldSql, newSql, options));
            sw.Stop();

            _lastResult = result;
            _lastElapsedMs = sw.ElapsedMilliseconds;
            ApplyResultToUi(result, sw.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            SetStatusDot("StatusDotError");
            LblStatus.Text = AppSettingsManager.Format("StatusFailedFmt", ex.Message);
            MessageBox.Show(this, ex.Message, AppSettingsManager.GetString("DialogErrorTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnCompare.IsEnabled = true;
        }
    }

    private void ApplyResultToUi(DiffResult result, long elapsedMs)
    {
        EditorMigration.Text = result.MigrationScript;
        bool hasOutput = !string.IsNullOrEmpty(result.MigrationScript);
        EmptyOutputOverlay.Visibility = hasOutput ? Visibility.Collapsed : Visibility.Visible;
        EditorMigration.ShowLineNumbers = hasOutput;
        EditorSelectedOld.Text = string.Empty;
        EditorSelectedNew.Text = string.Empty;

        ApplyChangeFilter();

        var combinedIssues = new List<IssueRow>();
        foreach (var err in result.ParseErrors)
            combinedIssues.Add(new IssueRow("ParseError", $"{err.Source} (Ln {err.Line}, Col {err.Column})", err.Message));
        foreach (var warn in result.Warnings)
            combinedIssues.Add(new IssueRow(warn.Severity.ToString(), warn.ObjectName, warn.Message));
        GridWarnings.ItemsSource = combinedIssues;

        SummaryPillsPanel.Visibility = Visibility.Visible;
        UpdateResultSummaryText(result, elapsedMs);

        BtnCopySql.IsEnabled = !string.IsNullOrEmpty(result.MigrationScript);
        BtnSaveSql.IsEnabled = !string.IsNullOrEmpty(result.MigrationScript);

        if (result.HasParseErrors)
        {
            SetStatusDot("StatusDotError");
            TabBtnIssues.IsChecked = true;
        }
        else
        {
            SetStatusDot("StatusDotReady");
            TabBtnMigration.IsChecked = true;
        }
    }

    private void UpdateResultSummaryText(DiffResult result, long elapsedMs)
    {
        int issuesCount = result.ParseErrors.Count + result.Warnings.Count;

        BadgeAdded.Text = AppSettingsManager.Format("BadgeAddedFmt", result.AddedCount);
        BadgeModified.Text = AppSettingsManager.Format("BadgeModifiedFmt", result.ModifiedCount);
        BadgeRemoved.Text = AppSettingsManager.Format("BadgeRemovedFmt", result.RemovedCount);

        BadgeWarnings.Text = AppSettingsManager.Format("BadgeWarningsFmt", result.Warnings.Count);
        BadgeWarningsBorder.Visibility = result.Warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        BadgeErrors.Text = AppSettingsManager.Format("BadgeErrorsFmt", result.ParseErrors.Count);
        BadgeErrorsBorder.Visibility = result.HasParseErrors ? Visibility.Visible : Visibility.Collapsed;

        TabBtnChanges.Content = AppSettingsManager.Format("TabChangesFmt", result.Changes.Count);
        TabBtnIssues.Content = AppSettingsManager.Format("TabWarningsFmt", issuesCount);

        LblElapsed.Text = AppSettingsManager.Format("StatusElapsedFmt", elapsedMs);
        LblStatus.Text = result.HasParseErrors
            ? AppSettingsManager.Format("StatusCompletedErrorsFmt", result.ParseErrors.Count)
            : result.HasChanges
                ? AppSettingsManager.Format("StatusCompletedChangesFmt", result.Changes.Count, result.DataChangesCount)
                : AppSettingsManager.GetString("StatusNoChanges");
    }

    private async void BtnLoadSample_Click(object sender, RoutedEventArgs e)
    {
        _oldFileName = null;
        _newFileName = null;
        _isSampleLoaded = true;
        EditorOld.Text = SampleScripts.OldSql;
        EditorNew.Text = SampleScripts.NewSql;
        LblOldTitle.Text = AppSettingsManager.GetString("OldSampleTitle");
        LblNewTitle.Text = AppSettingsManager.GetString("NewSampleTitle");
        await RunComparisonAsync();
    }

    private void BtnSwap_Click(object sender, RoutedEventArgs e)
    {
        (EditorOld.Text, EditorNew.Text) = (EditorNew.Text, EditorOld.Text);
        (_oldFileName, _newFileName) = (_newFileName, _oldFileName);
        (LblOldTitle.ToolTip, LblNewTitle.ToolTip) = (LblNewTitle.ToolTip, LblOldTitle.ToolTip);
        _isSampleLoaded = false;
        RefreshLocalizedDynamicText();
        LblStatus.Text = AppSettingsManager.GetString("StatusSwapped");
    }

    private void BtnClear_Click(object sender, RoutedEventArgs e)
    {
        EditorOld.Clear();
        EditorNew.Clear();
        EditorMigration.Clear();
        EditorSelectedOld.Clear();
        EditorSelectedNew.Clear();
        GridChanges.ItemsSource = null;
        GridWarnings.ItemsSource = null;

        _oldFileName = null;
        _newFileName = null;
        _isSampleLoaded = false;
        _lastResult = null;
        _lastElapsedMs = null;

        EmptyOutputOverlay.Visibility = Visibility.Visible;
        EditorOld.ShowLineNumbers = false;
        EditorNew.ShowLineNumbers = false;
        EditorMigration.ShowLineNumbers = false;
        SummaryPillsPanel.Visibility = Visibility.Collapsed;
        BtnCopySql.IsEnabled = false;
        BtnSaveSql.IsEnabled = false;
        SetStatusDot("StatusDotReady");
        RefreshLocalizedDynamicText();
        LblStatus.Text = AppSettingsManager.GetString("StatusCleared");
    }

    private void BtnOpenOld_Click(object sender, RoutedEventArgs e) => LoadSqlFileInto(isOld: true);
    private void BtnOpenNew_Click(object sender, RoutedEventArgs e) => LoadSqlFileInto(isOld: false);
    private void BtnClearOld_Click(object sender, RoutedEventArgs e) => ClearEditorSide(isOld: true);
    private void BtnClearNew_Click(object sender, RoutedEventArgs e) => ClearEditorSide(isOld: false);

    private void ClearEditorSide(bool isOld)
    {
        var editor = isOld ? EditorOld : EditorNew;
        var titleLabel = isOld ? LblOldTitle : LblNewTitle;
        editor.Clear();
        if (isOld) _oldFileName = null;
        else _newFileName = null;
        _isSampleLoaded = false;
        titleLabel.Text = AppSettingsManager.GetString(isOld ? "OldDefaultTitle" : "NewDefaultTitle");
        titleLabel.ToolTip = null;
    }

    private void LoadSqlFileInto(bool isOld)
    {
        var dlg = new OpenFileDialog
        {
            Title = AppSettingsManager.GetString(isOld ? "DialogSelectOldTitle" : "DialogSelectNewTitle"),
            Filter = "SQL Scripts (*.sql)|*.sql|Text Files (*.txt)|*.txt|All Files (*.*)|*.*"
        };

        if (dlg.ShowDialog(this) == true)
            LoadFileContent(dlg.FileName, isOld);
    }

    private void LoadFileContent(string filePath, bool isOld)
    {
        try
        {
            using var reader = new StreamReader(filePath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var editor = isOld ? EditorOld : EditorNew;
            var titleLabel = isOld ? LblOldTitle : LblNewTitle;

            editor.Text = reader.ReadToEnd();
            var fileName = Path.GetFileName(filePath);
            if (isOld) _oldFileName = fileName;
            else _newFileName = fileName;
            _isSampleLoaded = false;

            titleLabel.Text = fileName;
            titleLabel.ToolTip = filePath;
            LblStatus.Text = AppSettingsManager.Format("StatusLoadedFmt", fileName);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                AppSettingsManager.Format("DialogFileReadErrorFmt", ex.Message),
                AppSettingsManager.GetString("DialogFileErrorTitle"),
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void SqlDrop_PreviewDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OldCard_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            LoadFileContent(files[0], isOld: true);
    }

    private void NewCard_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
            LoadFileContent(files[0], isOld: false);
    }

    private void BtnCopySql_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(EditorMigration.Text))
        {
            Clipboard.SetText(EditorMigration.Text);
            LblStatus.Text = AppSettingsManager.GetString("StatusCopied");
        }
    }

    private void BtnSaveSql_Click(object sender, RoutedEventArgs e)
    {
        if (_lastResult is null || string.IsNullOrEmpty(_lastResult.MigrationScript))
            return;

        var dlg = new SaveFileDialog
        {
            Title = AppSettingsManager.GetString("DialogSaveTitle"),
            Filter = "SQL Script (*.sql)|*.sql|All Files (*.*)|*.*",
            FileName = $"Migration_{DateTime.Now:yyyyMMdd_HHmmss}.sql"
        };

        if (dlg.ShowDialog(this) == true)
        {
            File.WriteAllText(dlg.FileName, _lastResult.MigrationScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            LblStatus.Text = AppSettingsManager.Format("StatusSavedFmt", Path.GetFileName(dlg.FileName));
        }
    }

    private void GridChanges_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshSelectedChangeInspector();

    private void RefreshSelectedChangeInspector()
    {
        if (GridChanges.SelectedItem is DiffItem item)
        {
            var none = AppSettingsManager.GetString("LblNone");
            EditorSelectedOld.Text = item.OldDefinition ?? none;
            EditorSelectedNew.Text = item.NewDefinition ?? none;
        }
    }

    private async void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && BtnCompare.IsEnabled)
        {
            e.Handled = true;
            await RunComparisonAsync();
        }
    }

    private sealed record IssueRow(string Severity, string ObjectName, string Message);
}
