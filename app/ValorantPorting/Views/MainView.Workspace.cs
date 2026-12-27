using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using ValorantPorting.AppUtils;
using ValorantPorting.ViewModels;

namespace ValorantPorting.Views;

/// <summary>Window bounds and the periodic refresh of the live pages.</summary>
public partial class MainView
{
    private MainViewModel VM { get; }
    private Library Shelf => VM.Library;
    private bool _ready;
    private readonly Stopwatch _startup = Stopwatch.StartNew();
    private readonly DispatcherTimer _refresh = new() { Interval = TimeSpan.FromSeconds(12) };
    private void InitWorkspace()
    {
        // When Settings saves before the app is ready, reload the collection from the Home page.
        VM.ReloadCollectionRequested += () => { Navigate(0); return LoadCollection(); };
        if (Shelf.Width >= MinWidth && Shelf.Height >= MinHeight &&
            SystemParameters.WorkArea.IntersectsWith(new Rect(Shelf.Left, Shelf.Top, Shelf.Width, 40)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = Shelf.Left; Top = Shelf.Top; Width = Shelf.Width; Height = Shelf.Height;
            if (Shelf.Maximized) WindowState = WindowState.Maximized;
        }
        Closed += (_, _) =>
        {
            _refresh.Stop();
            VM.Files.Dispose();
            var r = RestoreBounds;
            if (!r.IsEmpty) { Shelf.Left = r.Left; Shelf.Top = r.Top; Shelf.Width = r.Width; Shelf.Height = r.Height; }
            Shelf.Maximized = WindowState == WindowState.Maximized;
            Shelf.Save();
        };
        _ready = true;
        VM.Files.Watch();
        _refresh.Tick += async (_, _) =>
        {
            if (VM.ActivePage == 2) VM.RequestDiagnostics();
            if (VM.ActivePage == 1) await VM.Files.RefreshIfChanged();
        };
        _refresh.Start();
    }
}
