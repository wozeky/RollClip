using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    public static readonly DependencyProperty HomeOpticsProperty =
        DependencyProperty.Register(nameof(HomeOptics),typeof(bool),typeof(MainWindow),new PropertyMetadata(false));
    public bool HomeOptics => (bool)GetValue(HomeOpticsProperty);
    private HomeRenderer? _homeRenderer;
    private bool _homeActive, _homeFailed, _homeQueued, _homeManual, _profilingLegacy;
    private bool _homeBench => _glassBench && Environment.GetEnvironmentVariable("ROLLCLIP_HOME_LAB")=="1";
    private float _hover, _stretch;
    private double? _drag;
    private Vector4 _homeFlow;
    private long _lastFlowInput;
    private Point _lastFlowPoint;
    private float _flowGain;

    // liquidGL-inspired local displacement, in DIPs. Reuse the finite spring
    // scheduler instead of keeping an animation loop alive over a static page.
    private void TrackGlass(Point point)
    {
        if(!_homeActive || _homeManual || !MotionCraft.CanAnimate) return;
        var now=Stopwatch.GetTimestamp();
        double ms=Stopwatch.GetElapsedTime(_lastFlowInput,now).TotalMilliseconds;
        var delta=point-_lastFlowPoint;
        _lastFlowInput=now;
        _lastFlowPoint=point;
        if(ms>100 || delta.LengthSquared<.001) return;
        if(!TopNavGlass.IsMouseOver && !CaptureGlassHost.IsMouseOver &&
           !HomeMetaballCanvas.IsMouseOver && !QualityGlassHost.IsMouseOver &&
           !DurationPillHost.IsMouseOver && !DurationPillHost.IsMouseCaptured) return;
        if(DurationPillHost.IsMouseOver || DurationPillHost.IsMouseCaptured) delta.Y=0;
        double length=delta.Length;
        if(length<.01) return;
        double strength=Math.Min(4,length*15/Math.Max(1,ms))/length;
        _homeFlow=new((float)point.X,(float)point.Y,(float)(delta.X*strength),(float)(delta.Y*strength));
        _flowGain=1;
        QueueHome();
        MotionCraft.Springs.Cancel(this,"HomeFlow");
        MotionCraft.Springs.Animate(this,"HomeFlow",1,0,GlassMotion.Unfold,
            value=>{ _flowGain=(float)Math.Clamp(value,0,1); QueueHome(); });
    }
    private bool ShouldUseHomeGlass => !_homeFailed && !_profilingLegacy && IsLoaded && IsVisible &&
        (_smokeMarker is null || _homeBench) && (_homeBench || IsActive) && HomePanel.IsVisible &&
        WindowState!=WindowState.Minimized && !_captureBusy && !_armed && !_sessionRecording &&
        _capture is null && _captureCleanupCount==0 && !SystemParameters.HighContrast &&
        !_settings.ReduceTransparency && _settings.GlassStyle==GlassStyleProfile.AppleLiquidGlass;

    private void InitializeHomeGlass()
    {
        Activated+=(_,_)=>{ if(_homeFailed) _homeFailed=false; };
        DpiChanged+=(_,_)=>ResetHomeDevice();
        RootSurface.PreviewMouseMove+=(_,e)=>TrackGlass(e.GetPosition(RootSurface));
        RootSurface.SizeChanged+=(_,_)=>QueueHome();
        foreach(var item in new FrameworkElement[]{TopNavGlass,DurationPillHost,CaptureGlassHost,QualityGlassHost,ReplayLength})
            item.SizeChanged+=(_,_)=>QueueHome();
        DurationFillPill.SizeChanged+=(_,_)=>QueueHome();
        HomePanel.IsVisibleChanged+=(_,_)=>Dispatcher.InvokeAsync(()=>
        {
            if(IsLoaded && !_homeFailed && _settings.GlassStyle==GlassStyleProfile.AppleLiquidGlass)
                SyncDesktopGlass();
        });
        foreach(var button in new FrameworkElement[]{ArmButton,SaveReplayButton,QuickUploadButton,HomeMetaballCanvas})
        {
            button.MouseEnter+=(_,_)=>HoverHome(1);
            button.MouseLeave+=(_,_)=>HoverHome(0);
        }
        DurationPillHost.PreviewMouseLeftButtonDown+=(_,e)=>
        {
            if(!_homeActive) return;
            DurationPillHost.CaptureMouse();
            MoveLens(e.GetPosition(ReplayLength).X);
            e.Handled=true;
        };
        DurationPillHost.PreviewMouseMove+=(_,e)=>
        {
            if(_homeActive && DurationPillHost.IsMouseCaptured) MoveLens(e.GetPosition(ReplayLength).X);
        };
        DurationPillHost.PreviewMouseLeftButtonUp+=(_,e)=>
        {
            if(!DurationPillHost.IsMouseCaptured) return;
            DurationPillHost.ReleaseMouseCapture();
            e.Handled=true;
        };
        DurationPillHost.LostMouseCapture+=(_,_)=>{ _drag=null; _stretch=0; QueueHome(); };
    }

    private void MoveLens(double x)
    {
        int count=ReplayLength.Items.Count;
        if(count==0 || ReplayLength.ActualWidth<=0) return;
        double step=ReplayLength.ActualWidth/count;
        x=Math.Clamp(x,step*.5,ReplayLength.ActualWidth-step*.5);
        _stretch=(float)Math.Min(1,Math.Abs(x-(_drag??x))/5);
        _drag=x;
        int index=Math.Clamp((int)(x/step),0,count-1);
        if(ReplayLength.SelectedIndex!=index) ReplayLength.SelectedIndex=index;
        QueueHome();
    }

    private void HoverHome(float target)
    {
        if(!_homeActive || _homeManual) return;
        MotionCraft.Springs.Animate(this,"HomeHover",_hover,target,GlassMotion.Unfold,
            v=>{ _hover=(float)Math.Clamp(v,0,1); QueueHome(); });
    }

    private void ResetHomeDevice()
    {
        _homeFailed=false;
        if(_homeActive)
        {
            HomeGlassLayer.Source=null;
            _homeRenderer?.Dispose();
            _homeRenderer=null;
            QueueHome();
        }
    }

    private void QueueHome()
    {
        if(!_homeActive || _homeManual || _homeQueued) return;
        _homeQueued=true;
        Dispatcher.InvokeAsync(()=>
        {
            _homeQueued=false;
            if(!_homeActive || _homeManual) return;
            if(!ShouldUseHomeGlass) { SyncDesktopGlass(); return; }
            try { DrawHome(0); }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                Trace.WriteLine("Home renderer unavailable: "+ex);
                _homeFailed=true;
                SyncDesktopGlass();
            }
        },DispatcherPriority.Render);
    }

    private void StartHomeGlass()
    {
        if(_homeActive) return;
        _homeActive=true;
        SetValue(HomeOpticsProperty,true);
        HomeGlow.BeginAnimation(OpacityProperty,null);
        if(AppleLiquidGlassSession.TryGet(BackdropStage,out var session))
            session?.SetRenderMode(AppleGlassRenderMode.Stopped);
        _appleNavController?.SyncState(false);
        ChromeGlass.ApplyGlobalStyle(GlassStyleProfile.Lite,true);
        foreach(var face in new[]{TopNavGlass,CaptureGlassHost,DurationPillHost,QualityGlassHost})
            face.SetExternalMaterialSuppressed(true);
        HomeMetaballShadow.Visibility=HomeMetaballBody.Visibility=HomeMetaballGloss.Visibility=Visibility.Collapsed;
        DurationFillPill.Opacity=0;
        HomeGlassLayer.Visibility=Visibility.Visible;
        BackdropStage.Opacity=0;
        QueueHome();
    }

    private void StopHomeGlass()
    {
        if(!_homeActive) return;
        _homeActive=false;
        SetValue(HomeOpticsProperty,false);
        MotionCraft.Springs.Cancel(this,"HomeHover");
        MotionCraft.Springs.Cancel(this,"HomeFlow");
        _lastFlowInput=0;
        _flowGain=0;
        _hover=_stretch=0;
        _drag=null;
        if(DurationPillHost.IsMouseCaptured) DurationPillHost.ReleaseMouseCapture();
        HomeGlassLayer.Visibility=Visibility.Collapsed;
        HomeGlassLayer.Source=null;
        BackdropStage.Opacity=1;
        _homeRenderer?.Dispose();
        _homeRenderer=null;
        DurationFillPill.Opacity=1;
        HomeMetaballShadow.Visibility=HomeMetaballBody.Visibility=HomeMetaballGloss.Visibility=Visibility.Visible;
        foreach(var face in new[]{TopNavGlass,CaptureGlassHost,DurationPillHost,QualityGlassHost})
            face.SetExternalMaterialSuppressed(false);
    }

    private void DrawHome(float time)
    {
        float dpi=(float)VisualTreeHelper.GetDpi(RootSurface).DpiScaleX;
        uint w=(uint)Math.Round(RootSurface.ActualWidth*dpi),h=(uint)Math.Round(RootSurface.ActualHeight*dpi);
        if(w<16 || h<16) return;
        if(_homeRenderer==null || _homeRenderer.Width!=w || _homeRenderer.Height!=h)
        {
            HomeGlassLayer.Source=null;
            _homeRenderer?.Dispose();
            _homeRenderer=null;
            _homeRenderer=new(w,h,_homeBench,new WindowInteropHelper(this).Handle,QueueHome);
            HomeGlassLayer.Source=_homeRenderer.Presenter.Source;
        }
        var scene=new GlassScene();
        Vector4 clip=new(0,0,w,h);
        Vector4 Box(FrameworkElement el)
        {
            var p=el.TranslatePoint(default,RootSurface);
            return new Vector4((float)p.X,(float)p.Y,(float)el.ActualWidth,(float)el.ActualHeight)*dpi;
        }
        void Add(FrameworkElement el,float radius)
            =>scene.Add(new(Box(el),clip,default,radius*dpi,0,scene.Groups,0,0));
        Add(TopNavGlass,20);
        Add(CaptureGlassHost,25);
        Add(DurationPillHost,25);
        Add(QualityGlassHost,18);
        var group=scene.Groups;
        foreach(var button in new FrameworkElement[]{ArmButton,SaveReplayButton,QuickUploadButton})
        {
            var box=Box(button);
            float grow=(button==SaveReplayButton?4:2)*dpi*_hover;
            if(button!=SaveReplayButton) box.X+=(button==ArmButton?-1:1)*4*dpi*(1-_hover);
            box+=new Vector4(-grow,-grow,2*grow,2*grow);
            scene.Add(new(box,clip,new(_hover,0,button.IsEnabled?1:0,(20+32*_hover)*dpi),
                box.W*.5f,1,group,0,0));
        }
        var track=Box(ReplayLength);
        var pill=Box(DurationPillHost);
        float x=_drag is double drag?track.X+(float)drag*dpi:Box(DurationNeedle).X+dpi;
        float rx=(24+6*_stretch)*dpi, ry=(16-1.25f*_stretch)*dpi;
        float inset=Math.Min(rx+3*dpi,pill.Z*.5f);
        x=Math.Clamp(x,pill.X+inset,pill.X+pill.Z-inset);
        Vector4 lens=new(x,pill.Y+pill.W*.5f,rx,ry);
        var flow=_homeFlow*new Vector4(1,1,_flowGain,_flowGain)*dpi;
        _homeRenderer.Draw(scene,time,dpi,WindowState==WindowState.Maximized?0:18*dpi,flow,lens);
    }
}
