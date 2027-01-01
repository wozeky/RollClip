using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RollClip.Core;

namespace RollClip.App;

public partial class MainWindow
{
    private async Task MeasureHomeAsync(string folder)
    {
        var log=Path.Combine(folder,"home.txt");
        void Report(string line) => File.AppendAllText(log,line+Environment.NewLine);
        async Task Idle(string name)
        {
            await Task.Delay(800);
            using var process=Process.GetCurrentProcess();
            long dispatch=_homeRenderer?.Dispatches??0, present=_homeRenderer?.Presents??0;
            int layouts=0;
            void Layout(object? s,EventArgs e)=>layouts++;
            RootSurface.LayoutUpdated+=Layout;
            var start=process.TotalProcessorTime;
            var clock=Stopwatch.StartNew();
            await Task.Delay(2500);
            var cpu=100*(process.TotalProcessorTime-start).TotalSeconds/clock.Elapsed.TotalSeconds/Environment.ProcessorCount;
            RootSurface.LayoutUpdated-=Layout;
            long draws=(_homeRenderer?.Dispatches??0)-dispatch;
            long shown=(_homeRenderer?.Presents??0)-present;
            Report($"{name} cpu={cpu:F2}% layouts={layouts} timer={_bufferTimer.IsEnabled} glow={HomeGlow.HasAnimatedProperties} springs={MotionCraft.Springs.ActiveCount} dispatches={draws} presents={shown}");
            if(_homeActive && (draws!=0 || shown!=0)) throw new InvalidOperationException("Non-static idle frame");
        }
        Report($"AllowsTransparency={AllowsTransparency} processors={Environment.ProcessorCount}");
        _profilingLegacy=true;
        _settings=_settings with { GlassStyle=GlassStyleProfile.AppleLiquidGlass, ReduceTransparency=false, Motion=true };
        UpdateInterfaceMotion();
        await Idle("old");
        HomeGlow.BeginAnimation(OpacityProperty,null);
        await Idle("old-no-glow");
        _profilingLegacy=false;
        UpdateInterfaceMotion();
        await Idle("tiled");
        if(!_homeActive || _homeRenderer==null) throw new InvalidOperationException("No WARP Home presenter");
        if(!AllowsTransparency) return;
        // Exercise the same tile lists with many independent groups, an odd
        // resolution, 125% DPI and a final clip across a shape. Offscreen only.
        using(var probe=new HomeRenderer(1001,751,true,0,()=>{}))
        {
            var stress=new GlassScene();
            for(int index=0;index<50;index++)
            {
                var rect=new System.Numerics.Vector4(8+index%10*100,20+index/10*145,82,58);
                stress.Add(new(rect,new(0,0,951,751),default,22,0,(uint)index,0,0));
            }
            var elapsed=new List<double>();
            for(int i=0;i<13;i++)
            {
                var timer=Stopwatch.StartNew();
                probe.Draw(stress,0,1.25f,20);
                if(i>0) elapsed.Add(timer.Elapsed.TotalMilliseconds);
            }
            elapsed.Sort();
            Report($"WARP 50 groups 1001x751 static backdrop 12 redraws median={(elapsed[5]+elapsed[6])/2:F2} ms");
        }

        _homeManual=true;
        var times=new List<double>();
        var pixels=new byte[1000*750*4];
        var target=new RenderTargetBitmap(1000,750,96,96,PixelFormats.Pbgra32);
        using var file=File.Create(Path.Combine(folder,"home.bgra"));
        for(int i=0;i<210;i++)
        {
            double t=i/60.0;
            _hover=(float)(.5-.5*Math.Cos(Math.Min(1,t/2)*2*Math.PI));
            double phase=Math.Clamp((t-.65)/2.6,0,1);
            MoveLens(ReplayLength.ActualWidth*(.5-.43*Math.Cos(phase*2*Math.PI)));
            RootSurface.UpdateLayout();
            // Simulate a lateral sweep across the merged buttons, then the track.
            var point=ReplayLength.TranslatePoint(new Point(_drag??0,ReplayLength.ActualHeight*.5),RootSurface);
            _flowGain=1;
            _homeFlow=t<.65
                ? new((float)(386+340*t),366,3.8f,1.2f)
                : new((float)point.X,(float)point.Y,(float)(4*Math.Sin(phase*2*Math.PI)),0);
            var clock=Stopwatch.StartNew();
            DrawHome((float)t);
            times.Add(clock.Elapsed.TotalMilliseconds);
            target.Clear();
            target.Render(RootSurface);
            target.CopyPixels(pixels,4000,0);
            file.Write(pixels);
            if(i==60 || i==0)
            {
                var png=new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(target));
                using var output=File.Create(Path.Combine(folder,$"home-{i}.png"));
                png.Save(output);
            }
            if(i%8==0) await System.Windows.Threading.Dispatcher.Yield();
        }
        times.Sort();
        Report($"WARP {_homeRenderer.Width}x{_homeRenderer.Height} 210 scripted frames, DrawHome incl. staging and WritePixels, excluding WPF snapshot, median={times[105]:F2} ms p95={times[199]:F2} ms");
    }
}
