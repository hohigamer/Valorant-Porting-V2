using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ValorantPorting.AppUtils;
using ValorantPorting.ViewModels;
using ValorantPorting.Views.Extensions;

namespace ValorantPorting.Features.Files;

/// <summary>The Files page: browse everything exported, preview it and reuse it.</summary>
public partial class FilesPage : UserControl, IPageMotion
{
    private MainViewModel _main = null!;
    private FilesViewModel VM = null!;
    private bool _initialized;

    public FilesPage()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_initialized || DataContext is not MainViewModel vm) return;
        _initialized = true;
        _main = vm;
        VM = vm.Files;
        Root.DataContext = VM;
        Init();
    }

    private void Init()
    {
        VM.PropertyChanged += OnFilesPropertyChanged;
        // Sizes and dates follow the language's culture, so rebind the details when it changes.
        LocalizationManager.LanguageChanged += () => { FileDetail.DataContext = null; FileDetail.DataContext = VM.SelectedFile; };
    }

    private void OnFilesPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FilesViewModel.FileSummary):
                Motion.SwapText(FileSummaryText, VM.FileSummary);
                break;
            case nameof(FilesViewModel.ExportFiles):
                var none = VM.HasExports && VM.ExportFiles.Count == 0;
                if (none && FilesNoMatch.Visibility != Visibility.Visible) Motion.Show(FilesNoMatch, MotionVariant.Rise);
                FilesNoMatch.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
                break;
            case nameof(FilesViewModel.HasExports) when VM.HasExports:
                Motion.Show(FileTools, MotionVariant.Drop);
                Motion.Show(FileBrowser, MotionVariant.Rise, .05);
                break;
            case nameof(FilesViewModel.HasExports):
                Motion.Show(FilesEmpty, MotionVariant.Rise);
                break;
        }
    }

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && int.TryParse(button.Tag?.ToString(), out var page)) _main.ActivePage = page;
    }

    private void OnFileKindChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.AddedItems.Count == 0 || FileKindChips.ItemContainerGenerator.ContainerFromItem(e.AddedItems[0]) is not FrameworkElement chip) return;
        Motion.Pulse(chip, 1.05);
        if (FilesList.IsVisible) Motion.Show(FilesList, MotionVariant.Refresh);
        if (FilesList.Items.Count > 0) FilesList.ScrollIntoView(FilesList.Items[0]);
    }

    private async void OnFileSelected(object sender, SelectionChangedEventArgs e)
    {
        FileDetail.DataContext = VM.SelectedFile;
        if (VM.SelectedFile is not { } file)
        {
            if (FileDetail.IsVisible) Motion.CrossFade(FileDetail, FileNoSelection);
            return;
        }
        if (!FileDetail.IsVisible) Motion.CrossFade(FileNoSelection, FileDetail);
        else Motion.Show(FileDetail, e.RemovedItems.Count > 0 && FilesList.Items.IndexOf(e.RemovedItems[0]) > FilesList.SelectedIndex
            ? MotionVariant.SwapBackward : MotionVariant.SwapForward);
        FileStudio.Visibility = file.IsImage ? Visibility.Visible : Visibility.Collapsed;
        FileCopy.SetResourceReference(ContentControl.ContentProperty, "FileCopyPath");
        FileDimensions.Text = "";
        FileDimensionsLabel.Visibility = FileDimensions.Visibility = Visibility.Collapsed;
        var dims = file.IsImage ? await Task.Run(() => FileThumbs.Dimensions(file.FullPath)) : null;
        if (VM.SelectedFile != file) return;
        FileDimensionsLabel.Visibility = FileDimensions.Visibility = dims is null ? Visibility.Collapsed : Visibility.Visible;
        if (dims is { } d) Motion.SwapText(FileDimensions, $"{d.Width:N0} × {d.Height:N0}");
    }

    private void OnFilesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        RevealFile(sender, e);
        e.Handled = true;
    }

    private void OnFileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(FilesList, source) is not null)
            RevealFile(sender, e);
    }

    private void RevealFile(object sender, RoutedEventArgs e)
    {
        if (VM.SelectedFile is not { } file) return;
        try
        {
            if (File.Exists(file.FullPath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file.FullPath}\"") { UseShellExecute = false });
            else
            {
                AppLog.Warning($"{file.Name} no longer exists.");
                _ = VM.RefreshCommand.ExecuteAsync(null);
            }
        }
        catch (Exception ex) { AppLog.Warning(ex.Message); }
    }

    private void CopyFilePath(object sender, RoutedEventArgs e)
    {
        if (VM.SelectedFile is not { } file) return;
        try
        {
            Clipboard.SetText(file.FullPath);
            FileCopy.Content = LocalizationManager.Get("FileCopied");
            Motion.Pulse(FileCopy);
        }
        catch (Exception ex) { AppLog.Warning(ex.Message); }
    }

    private void InspectFile(object sender, RoutedEventArgs e)
    {
        if (VM.SelectedFile is not { IsImage: true } file || !File.Exists(file.FullPath)) return;
        _main.InspectTexture(file.FullPath);
    }

    // "Focus": the header actions slide in from the right while the content draws into focus.
    public void Enter(Stage stage)
    {
        stage.TitleIn(this);
        var actions = Stage.Shown(HeaderActions);
        for (var i = 0; i < actions.Count; i++)
            stage.Arrive(actions[i], 16, 0, .06 + i * .05, .34);
        if (FilesEmpty.IsVisible)
        {
            var parts = Stage.Shown(FilesEmpty);
            for (var i = 0; i < parts.Count; i++)
                stage.Fade(parts[i], 0, 1, .12 + i * .05, .24).Scale(parts[i], .94, 1, .12 + i * .05, .4);
            return;
        }
        stage.Arrive(FileTools, 0, 8, .1, .34);
        stage.Fade(FilesCard, 0, 1, .16, .26).Scale(FilesCard, .97, 1, .16, .46);
        stage.Fade(FileDetailCard, 0, 1, .24, .26).Scale(FileDetailCard, .97, 1, .24, .46);
    }

    public void Leave(Stage stage)
    {
        stage.Fade(Root, 1, 0, 0, .22, Stage.Away).Scale(Root, 1, .97, 0, .26, Stage.Away);
    }
}
