using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using ValorantPorting.AppUtils;
using ValorantPorting.Services;
using ValorantPorting.ViewModels;

namespace ValorantPorting.Features.Assets;

public partial class AnimationBrowser : UserControl
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(15) };
    private readonly Stopwatch _clock = new();
    private readonly List<AnimationEntry> _all = new();
    private readonly SemaphoreSlim _decoder = new(1);
    private CancellationTokenSource _request = new();
    private MotionClip? _clip;
    private PoseMannequin? _mannequin;
    private Model3DGroup? _bones;
    private bool _showBones;
    private bool _started, _done, _descending;
    private string _query="", _agent="", _type="";
    private int _startFrame;
    private Matrix4x4[] _world = Array.Empty<Matrix4x4>();
    private readonly List<(int Bone,int Parent,float Radius,MatrixTransform3D Transform)> _segments = new();
    private double _yaw=.32, _pitch=.06, _zoom=1;
    private Point _mouse;
    private Vector3 _center;
    private float _extent, _restExtent;
    public event Action<string[]>? AgentsReady;

    private MainViewModel _vm = null!;

    /// <summary>Connects the panel to the window's view model; the main window calls it once.</summary>
    public void Attach(MainViewModel vm) => _vm = vm;

    public AnimationBrowser()
    {
        InitializeComponent();
        _timer.Tick += (_,_) =>
        {
            if (_clip == null) return;
            Timeline.Value = (_startFrame+(long)(_clock.Elapsed.TotalSeconds*_clip.Fps))%_clip.Count;
        };
        LocalizationManager.LanguageChanged += Relocalize;
    }

    private static string L(string key) => LocalizationManager.Get(key);

    private void Relocalize()
    {
        if (_started) Refresh();
        Play.Content=L(_timer.IsEnabled ? "AnimPause" : "AnimPlay");
        Status.Text=L("AnimArmatureHint");
        if (Clips.SelectedItem is not AnimationEntry entry) { Title.Text=L("AnimPreview"); Info.Text=L("AnimSelectClip"); FrameLabel.Text=Frame(0,0); return; }
        if (_clip==null) { Info.Text=entry.Agent+"  ·  "+entry.CategoryLabel; return; }
        Info.Text=ClipInfo(entry,_clip);
        SetPreview();
        FrameLabel.Text=Frame((int)Timeline.Value,_clip.Count-1);
    }
    private static string Frame(int frame,int last) => string.Format(L("AnimFrame"),frame,last);
    private static string ClipInfo(AnimationEntry entry,MotionClip clip) =>
        $"{entry.Agent}  ·  {entry.View}  ·  {clip.Fps:0.##} fps  ·  {clip.Count} "+L(clip.Count==1 ? "AnimFrameUnit" : "AnimFramesUnit");

    private async void Open(object sender,RoutedEventArgs e)
    {
        if (_started) { if (_clip == null && Clips.SelectedItem != null) LoadSelected(); return; }
        if (_vm.Loaders == null) return;
        _started=true;
        try
        {
            Count.Text=L("AnimIndexing");
            var characters=_vm.Loaders.Characters;
            characters.Gate.Unpause();
            await characters.Execute();
            var agents=AnimationEntry.AgentNames(characters.Scanner.Agents.Select(a => (a.MainPath, a.Name)));
            AgentsReady?.Invoke(agents.Values.Distinct().OrderBy(n=>n).ToArray());
            // Usually already indexed by the startup preload; otherwise show the count while it runs.
            var counter=new WorkCounter();
            var index=AnimationEntry.LoadAsync(_vm.Game,agents,counter);
            var scanned=!index.IsCompleted;
            while (!index.IsCompleted)
            {
                if (counter.Total>1) Count.Text=$"{L("AnimIndexing")} {counter.Fraction:P0}";
                await Task.WhenAny(index,Task.Delay(250));
            }
            _all.AddRange(await index);
            _done=true;
            if (scanned) AssetPreloader.SettleAfterScan();
            AgentsReady?.Invoke(_all.Select(a=>a.Agent).Distinct().OrderBy(n=>n).ToArray());
            Refresh();
        }
        catch(Exception ex) { _started=false; _all.Clear(); Count.Text=L("AnimIndexFailed"); Message.Text=ex.Message; Log.Error(ex,"Animation scan failed"); }
    }
    private void Leave(object sender,RoutedEventArgs e)
    {
        Pause(); _request.Cancel();
    }
    public void Filter(string query,string? agent,string? category,bool descending)
    {
        // Opening the tab applies the filters again: unchanged, the list and its scroll position stay.
        if (_filtered && query.Trim()==_query && (agent??"")==_agent && (category??"")==_type && descending==_descending) return;
        _filtered=true;
        _query=query.Trim(); _agent=agent??""; _type=category??""; _descending=descending; Refresh();
    }
    private bool _filtered;
    private bool _refreshing;
    private void Refresh()
    {
        var old=Clips.SelectedItem as AnimationEntry;
        var hits=_all.Where(a=>(_agent=="" || a.Agent==_agent) && (_type=="" || a.Category==_type) &&
            (_query=="" || a.Name.Contains(_query,StringComparison.OrdinalIgnoreCase) ||
             a.Path.Contains(_query,StringComparison.OrdinalIgnoreCase) || a.Agent.Contains(_query,StringComparison.OrdinalIgnoreCase)));
        var rows=(_descending ? hits.OrderByDescending(a=>a.Name) : hits.OrderBy(a=>a.Name)).ThenBy(a=>a.Agent).ThenByDescending(a=>a.View).ToArray();
        _refreshing=true;
        try { Clips.ItemsSource=rows; Clips.SelectedItem=old; }
        finally { _refreshing=false; }
        if (old!=null && Clips.SelectedItem==null) LoadSelected();
        Count.Text=(rows.Length==1 ? L("AnimClipSingle") : string.Format(L("AnimClipCount"),rows.Length))+(_done?"":L("AnimStillIndexing"));
    }
    private void Choose(object sender,SelectionChangedEventArgs e) { if (!_refreshing) LoadSelected(); }
    private async void LoadSelected()
    {
        Pause();
        _request.Cancel(); _request.Dispose(); _request=new();
        var token=_request.Token;
        _clip=null; _mannequin=null; _bones=null; Skeleton.Content=null; _segments.Clear(); Transport.IsEnabled=false;
        SwitchView.IsEnabled=false;
        Timeline.Value=Timeline.Maximum=0; FrameLabel.Text=Frame(0,0);
        Title.Text=L("AnimPreview"); Title.ToolTip=null; Info.Text=L("AnimSelectClip"); Message.Text="";
        Status.Text=L("AnimArmatureHint");
        if (Clips.SelectedItem is not AnimationEntry entry) return;
        Title.Text=entry.Name; Title.ToolTip=entry.Path; Info.Text=entry.Agent+"  ·  "+entry.CategoryLabel;
        Message.Text=L("AnimDecoding");
        try
        {
            await _decoder.WaitAsync(token);
            MotionClip clip;
            try { clip=await Task.Run(()=>entry.Load(_vm.Game),token); }
            finally { _decoder.Release(); }
            if (token.IsCancellationRequested) return;
            _clip=clip; _world=new Matrix4x4[clip.Names.Length];
            Info.Text=ClipInfo(entry,clip);
            Timeline.Maximum=clip.Count-1;
            BuildSkeleton(clip);
            DrawFrame(0);
            Message.Text="";
            Transport.IsEnabled=true; Play.IsEnabled=clip.Count>1;
            if (clip.Count>1) Resume();
        }
        catch(OperationCanceledException) { }
        catch(Exception ex)
        {
            if (!token.IsCancellationRequested) { _clip=null; Message.Text=L("AnimPreviewFailed")+ex.Message; Log.Warning(ex,"Animation {Path}",entry.Path); }
        }
    }

    private void BuildSkeleton(MotionClip clip)
    {
        var group=new Model3DGroup();
        // Shared tapered joint geometry. Only the per-bone transforms change during playback.
        var bone=new MeshGeometry3D {
            Positions=new Point3DCollection { new(0,0,0),new(1,0,.25),new(0,1,.25),new(-1,0,.25),new(0,-1,.25),new(0,0,1) },
            TriangleIndices=new Int32Collection { 0,2,1,0,3,2,0,4,3,0,1,4,1,2,5,2,3,5,3,4,5,4,1,5 }
        };
        bone.Freeze();
        var center=new DiffuseMaterial(Brushes.WhiteSmoke);
        var left=new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(71,214,240)));
        var right=new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(255,82,103)));
        clip.Pose(0,_world);
        var low=new Vector3(float.MaxValue); var high=new Vector3(float.MinValue);
        for(int i=0;i<clip.Names.Length;i++)
        {
            int parent=clip.Parents[i];
            var name=clip.Names[i];
            if(parent<0 || parent>=i || Regex.IsMatch(name,"Camera|Twst|Twist|_Ndl|Weapon|Attach|_IK|^IK_|Socket|^Root$|^Splitter$|Target|Helper|Pole",RegexOptions.IgnoreCase)) continue;
            var a=_world[parent].Translation; var b=_world[i].Translation;
            var length=Vector3.Distance(a,b);
            if (!float.IsFinite(length) || length>1.1f || length<.001f) continue;
            var transform=new MatrixTransform3D();
            var mat=name.StartsWith("L_")?left:name.StartsWith("R_")?right:center;
            group.Children.Add(new GeometryModel3D(bone,mat){BackMaterial=mat,Transform=transform});
            _segments.Add((i,parent,Math.Clamp(length*.18f,.003f,.047f),transform));
            low=Vector3.Min(low,Vector3.Min(a,b)); high=Vector3.Max(high,Vector3.Max(a,b));
        }
        if (_segments.Count==0) throw new InvalidOperationException(LocalizationManager.Get("ErrNoJoints"));
        _bones=group;
        _mannequin=new PoseMannequin(clip);
        if (_mannequin.Available)
        {
            clip.Pose(-1,_world);
            _mannequin.Update(_world);
            var bounds=_mannequin.Model.Bounds;
            low=new Vector3((float)bounds.X,(float)bounds.Y,(float)bounds.Z);
            high=low+new Vector3((float)bounds.SizeX,(float)bounds.SizeY,(float)bounds.SizeZ);
        }
        SwitchView.IsEnabled=_mannequin.Available;
        SetPreview();
        _center=(low+high)/2;
        _restExtent=_extent=Math.Max(.3f,Math.Max(high.Z-low.Z,new Vector2(high.X-low.X,high.Y-low.Y).Length()));
        _zoom=1; _yaw=.32; _pitch=.06; CameraPose();
    }
    private void SetPreview()
    {
        bool mannequin=!_showBones && _mannequin is { Available:true };
        Skeleton.Content=mannequin ? _mannequin!.Model : _bones;
        SwitchView.Content=L(mannequin ? "AnimSkeleton" : "AnimMannequin");
    }
    private void SwitchPreview(object sender,RoutedEventArgs e)
    {
        _showBones=!_showBones;
        SetPreview();
        DrawFrame((int)Timeline.Value);
    }
    private void DrawFrame(int frame)
    {
        if (_clip==null) return;
        FrameLabel.Text=Frame(frame,_clip.Count-1);
        PreviousFrame.IsEnabled=frame>0;
        NextFrame.IsEnabled=frame<_clip.Count-1;
        _clip.Pose(frame,_world);
        if (_mannequin is { Available:true })
        {
            _mannequin.Update(_world);
            // Character-select clips can start well outside the eventual stage.
            // Frame the same body in both modes without zooming in on every crouch.
            var bounds=_mannequin.Model.Bounds;
            if (!bounds.IsEmpty && double.IsFinite(bounds.SizeX+bounds.SizeY+bounds.SizeZ))
            {
                _center=new Vector3((float)(bounds.X+bounds.SizeX*.5),
                    (float)(bounds.Y+bounds.SizeY*.5),(float)(bounds.Z+bounds.SizeZ*.5));
                _extent=Math.Max(_restExtent,(float)Math.Max(bounds.SizeZ,
                    Math.Sqrt(bounds.SizeX*bounds.SizeX+bounds.SizeY*bounds.SizeY)));
                CameraPose();
            }
            if (!_showBones) return;
        }
        foreach(var (bone,parent,radius,transform) in _segments)
        {
            var a=_world[parent].Translation; var z=_world[bone].Translation-a;
            if (z.LengthSquared()<1e-10f) { transform.Matrix=new Matrix3D(0,0,0,0,0,0,0,0,0,0,0,0,a.X,a.Y,a.Z,1); continue; }
            var dir=Vector3.Normalize(z);
            var x=Vector3.Normalize(Vector3.Cross(Math.Abs(dir.Z)>.98?Vector3.UnitY:Vector3.UnitZ,dir))*radius;
            var y=Vector3.Cross(dir,x);
            transform.Matrix=new Matrix3D(x.X,x.Y,x.Z,0,y.X,y.Y,y.Z,0,z.X,z.Y,z.Z,0,a.X,a.Y,a.Z,1);
        }
    }
    private void ViewportChanged(object sender,SizeChangedEventArgs e) { if (_extent>0) CameraPose(); }
    private void CameraPose()
    {
        var v=new Vector3D(Math.Cos(_yaw)*Math.Cos(_pitch),Math.Sin(_yaw)*Math.Cos(_pitch),Math.Sin(_pitch))*8;
        Camera.Position=new Point3D(_center.X,_center.Y,_center.Z)+v; Camera.LookDirection=-v;
        Camera.Width=_extent*1.14*_zoom*Math.Max(1,Viewport.ActualWidth/Math.Max(1,Viewport.ActualHeight));
    }
    private void Drag(object s,MouseButtonEventArgs e) { _mouse=e.GetPosition(this); ((Grid)s).CaptureMouse(); }
    private void DropOrbit(object s,MouseButtonEventArgs e) => ((Grid)s).ReleaseMouseCapture();
    private void Orbit(object s,MouseEventArgs e)
    {
        if (!((Grid)s).IsMouseCaptured) return;
        var p=e.GetPosition(this); var delta=p-_mouse; _mouse=p;
        _yaw-=delta.X*.012; _pitch=Math.Clamp(_pitch+delta.Y*.012,-1.52,1.52); CameraPose();
    }
    private void Zoom(object s,MouseWheelEventArgs e) { _zoom=Math.Clamp(_zoom*Math.Pow(.85,e.Delta/120d),.08,10); CameraPose(); e.Handled=true; }
    private void Pause() { _timer.Stop(); _clock.Stop(); Play.Content=L("AnimPlay"); }
    private void Resume() { _startFrame=(int)Timeline.Value; _clock.Restart(); _timer.Start(); Play.Content=L("AnimPause"); }
    private void Toggle(object s,RoutedEventArgs e) { if (_timer.IsEnabled) Pause(); else Resume(); }
    private void StepFrame(object sender,RoutedEventArgs e)
    {
        Pause();
        Timeline.Value=Math.Clamp(Timeline.Value+(sender==NextFrame ? 1 : -1),0,Timeline.Maximum);
    }
    private void Scrub(object s,RoutedEventArgs e) => Pause();
    private void Seek(object s,RoutedPropertyChangedEventArgs<double> e) => DrawFrame((int)e.NewValue);
    private void SendFull(object s,RoutedEventArgs e) => Submit(null);
    private void SendPose(object s,RoutedEventArgs e) { Pause(); Submit((int)Timeline.Value); }
    private void Submit(int? frame)
    {
        if (_clip==null) return;
        var job=_vm.ImportAnimation(_clip.Entry,frame);
        Status.SetBinding(TextBlock.TextProperty,new System.Windows.Data.Binding(nameof(WorkItem.Status)){Source=job});
    }
}
