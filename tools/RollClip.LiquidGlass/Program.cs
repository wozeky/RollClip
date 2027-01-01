using System.Diagnostics;
using System.Drawing.Imaging;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

const int W = 960, H = 540, Fps = 60, Count = 240;
Directory.CreateDirectory("out");
using var device = D3D11.D3D11CreateDevice(DriverType.Warp, DeviceCreationFlags.None, FeatureLevel.Level_11_0);
using var ctx = device.ImmediateContext;
using var constants = device.CreateBuffer(new BufferDescription
{
    ByteWidth = (uint)Marshal.SizeOf<Scene>(), BindFlags = BindFlags.ConstantBuffer, Usage = ResourceUsage.Default
});
ctx.CSSetConstantBuffer(0, constants);
ID3D11ComputeShader Load(string name) => device.CreateComputeShader(File.ReadAllBytes(name + ".cso"));
using var backdrop = Load("Backdrop");
using var reduce = Load("Reduce");
using var adapt = Load("Adapt");
using var composite = Load("Composite");
using var glyph = new Surface(device,240,120,Format.R8G8B8A8_UNorm);
using var full = new Surface(device,W,H);
using var half = new Surface(device,W/2,H/2);
using var quarter = new Surface(device,W/4,H/4);
using var eighth = new Surface(device,W/8,H/8);
using var first = new Surface(device,2,1);
using var second = new Surface(device,2,1);
using var output = new Surface(device,W,H,Format.R8G8B8A8_UNorm);
using var staging = device.CreateTexture2D(new Texture2DDescription(Format.R8G8B8A8_UNorm,
    W,H,1,1,BindFlags.None,ResourceUsage.Staging,CpuAccessFlags.Read));
using var font = new System.Drawing.Font("Segoe UI",15,FontStyle.Bold,GraphicsUnit.Pixel);
using var large = new System.Drawing.Font("Segoe UI",32,FontStyle.Bold,GraphicsUnit.Pixel);
using var center = new StringFormat { Alignment=StringAlignment.Center, LineAlignment=StringAlignment.Center };
using (var mask = new Bitmap(240,120))
{
    using (var g = Graphics.FromImage(mask))
    {
        g.Clear(Color.Black);
        g.DrawString("ROLLCLIP",font,Brushes.White,120,60,center);
    }
    var bits = mask.LockBits(new Rectangle(0,0,240,120), ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
    byte[] bytes = new byte[240*120*4];
    Marshal.Copy(bits.Scan0,bytes,0,bytes.Length);
    mask.UnlockBits(bits);
    ctx.UpdateSubresource<byte>(bytes,glyph.Texture,0,960);
}

void Run(ID3D11ComputeShader shader, Surface target, params Surface?[] inputs)
{
    ctx.CSSetShader(shader);
    for (int i=0;i<inputs.Length;i++) ctx.CSSetShaderResource((uint)i,inputs[i]?.View);
    ctx.CSSetUnorderedAccessView(0,target.Write);
    ctx.Dispatch((target.Width+7)/8,(target.Height+7)/8,1);
    ctx.CSSetUnorderedAccessView(0,null);
    for (int i=0;i<inputs.Length;i++) ctx.CSSetShaderResource((uint)i,null);
}

using var bitmap = new Bitmap(W,H,PixelFormat.Format32bppArgb);
byte[] pixels = new byte[W*H*4];
foreach (string name in new[]{"grid","wave"})
{
    var timings = new List<double>();
    using var raw = File.Create(name+".bgra");
    for(int frame=0;frame<Count;frame++)
    {
        float t=frame/(float)Fps;
        float pulse=.5f-.5f*MathF.Cos(t*MathF.PI);
        float gap=153-38*pulse;
        var scene=new Scene(new(t,name=="grid"?1:0,pulse,480-105*MathF.Cos(t*MathF.PI/2)),
            new(480-gap,210,0,54+6*pulse),new(480,210,0,68),
            new(480+gap,210,0,54),new(480,386,276,42));
        var prev=frame%2==0?first:second;
        var next=frame%2==0?second:first;
        long start=Stopwatch.GetTimestamp();
        ctx.UpdateSubresource(scene,constants);
        Run(backdrop,full,glyph);
        Run(reduce,half,full);
        Run(reduce,quarter,half);
        Run(reduce,eighth,quarter);
        Run(adapt,next,null,null,null,eighth,prev);
        Run(composite,output,full,half,quarter,eighth,next);
        ctx.CopyResource(staging,output.Texture);
        var mapped=ctx.Map(staging,0,MapMode.Read,Vortice.Direct3D11.MapFlags.None);
        timings.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        try
        {
            for(int y=0;y<H;y++) Marshal.Copy(mapped.DataPointer+y*(int)mapped.RowPitch,pixels,y*W*4,W*4);
        }
        finally { ctx.Unmap(staging,0); }
        for(int i=0;i<pixels.Length;i+=4) (pixels[i],pixels[i+2])=(pixels[i+2],pixels[i]);
        var rect=new Rectangle(0,0,W,H);
        var bits=bitmap.LockBits(rect,ImageLockMode.WriteOnly,PixelFormat.Format32bppArgb);
        Marshal.Copy(pixels,0,bits.Scan0,pixels.Length);
        bitmap.UnlockBits(bits);
        using(var g=Graphics.FromImage(bitmap))
        {
            void Label(string label, System.Drawing.Font f, float x,float y)
            {
                g.DrawString(label,f,Brushes.Black,x+1,y+1,center);
                g.DrawString(label,f,Brushes.White,x,y,center);
            }
            Label("RECORD",font,scene.Left.X,210);
            Label("F8",large,480,208);
            Label("SHARE",font,scene.Right.X,210);
            Label("Clip length",font,247,386);
            Label($"{MathF.Round(30+(scene.Params.W-480)/7)} SEC",font,708,386);
        }
        if(frame==0 || frame==60) bitmap.Save($"out/{name}-{frame}.png",ImageFormat.Png);
        bits=bitmap.LockBits(rect,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
        Marshal.Copy(bits.Scan0,pixels,0,pixels.Length);
        bitmap.UnlockBits(bits);
        raw.Write(pixels);
    }
    timings.Sort();
    string report=FormattableString.Invariant($"WARP {name}, {Count} frames, dispatch to staging map incl. sync, median {timings[Count/2]:F2} ms, p95 {timings[227]:F2} ms");
    Console.WriteLine(report);
    File.AppendAllText("out/timings.txt",report+Environment.NewLine);
}
ctx.ClearState();

[StructLayout(LayoutKind.Sequential)]
readonly record struct Scene(Vector4 Params,Vector4 Left,Vector4 Center,Vector4 Right,Vector4 Rail);

sealed class Surface : IDisposable
{
    public readonly uint Width,Height;
    public readonly ID3D11Texture2D Texture;
    public readonly ID3D11ShaderResourceView View;
    public readonly ID3D11UnorderedAccessView Write;
    public Surface(ID3D11Device device,uint width,uint height,Format format=Format.R16G16B16A16_Float)
    {
        Width=width;
        Height=height;
        Texture=device.CreateTexture2D(new Texture2DDescription(format,width,height,1,1,
            BindFlags.ShaderResource|BindFlags.UnorderedAccess));
        View=device.CreateShaderResourceView(Texture);
        Write=device.CreateUnorderedAccessView(Texture);
    }
    public void Dispose() { Write.Dispose(); View.Dispose(); Texture.Dispose(); }
}
