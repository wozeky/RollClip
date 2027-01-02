using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Media;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Format = Vortice.DXGI.Format;

namespace RollClip.App;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct GlassShape(Vector4 Rect, Vector4 ClipRect, Vector4 Motion,
    float CornerRadius, uint ShapeKind, uint GroupId, uint LayerId, uint MaterialProfile, Vector3 Padding = default);

internal sealed class GlassScene
{
    internal const int Limit = 256;
    internal readonly GlassShape[] Shapes = new GlassShape[Limit];
    internal readonly Vector4[] Bounds = new Vector4[Limit];
    internal uint Count, Groups;
    internal void Add(GlassShape item)
    {
        if (Count >= Limit || item.GroupId > Groups || item.GroupId >= Limit)
            throw new InvalidOperationException("Glass scene capacity or non-contiguous group");
        var box = item.Rect;
        box.Z += box.X;
        box.W += box.Y;
        ref var b = ref Bounds[item.GroupId];
        if (item.GroupId == Groups)
        {
            if (Count > 0 && item.LayerId < Shapes[Count-1].LayerId)
                throw new InvalidOperationException("Layers must be ordered");
            b = box;
            Groups++;
        }
        else
        {
            var prior = Shapes[Count-1];
            if (item.GroupId != prior.GroupId || item.LayerId != prior.LayerId ||
                item.ClipRect != prior.ClipRect || item.MaterialProfile != prior.MaterialProfile)
                throw new InvalidOperationException("Incompatible fused shapes");
            b = new(Math.Min(b.X,box.X),Math.Min(b.Y,box.Y),Math.Max(b.Z,box.Z),Math.Max(b.W,box.W));
        }
        Shapes[Count++] = item;
    }
}

internal interface IGlassPresenter : IDisposable
{
    ImageSource Source { get; }
    void Present(ID3D11DeviceContext ctx, ID3D11Texture2D output);
}

internal sealed class HomeRenderer : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Frame(uint Width,uint Height,uint Count,uint Groups,
        float Time,float Reset,float Scale,float Corner,Vector4 Flow,
        Vector4 NavLens,Vector4 ControlLens,Vector4 LensParams,Vector4 NavTrack,Vector4 CoreState);

    private static readonly Lazy<Dictionary<string,byte[]>> Bytecode = new(() =>
    {
        using var source = typeof(HomeRenderer).Assembly.GetManifestResourceStream("Home.hlsl")!;
        using var ms = new MemoryStream();
        source.CopyTo(ms);
        string[] entries = ["Backdrop","Reduce","Adapt","Composite","VS","PS"];
        return entries.ToDictionary(x=>x,x=>Compile(ms.ToArray(),x));
    });

    [DllImport("d3dcompiler_47.dll", ExactSpelling=true)]
    private static extern int D3DCompile(byte[] source,nuint size,string name,nint defines,nint include,
        string entry,string profile,uint flags,uint flags2,out nint code,out nint errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate nint BlobCall(nint self);
    private static byte[] ReadBlob(nint blob)
    {
        nint Call(int index) => Marshal.GetDelegateForFunctionPointer<BlobCall>(
            Marshal.ReadIntPtr(Marshal.ReadIntPtr(blob),index*IntPtr.Size))(blob);
        byte[] bytes=new byte[checked((int)Call(4))];
        Marshal.Copy(Call(3),bytes,0,bytes.Length);
        return bytes;
    }
    private static byte[] Compile(byte[] src,string entry)
    {
        string target=entry switch { "VS"=>"vs_5_0","PS"=>"ps_5_0",_=>"cs_5_0" };
        int hr=D3DCompile(src,(nuint)src.Length,"Home.hlsl",0,0,entry,target,1u<<15,0,out var code,out var errors);
        try
        {
            if(hr<0) throw new InvalidOperationException(errors==0 ? hr.ToString() : System.Text.Encoding.UTF8.GetString(ReadBlob(errors)));
            return ReadBlob(code);
        }
        finally { if(code!=0) Marshal.Release(code); if(errors!=0) Marshal.Release(errors); }
    }

    private readonly Stack<IDisposable> _resources = new();
    private T Own<T>(T item) where T:IDisposable { _resources.Push(item); return item; }
    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _ctx;
    private readonly ID3D11Buffer _frame,_shapes,_bounds;
    private readonly ID3D11ShaderResourceView _faces,_boxes;
    private readonly ID3D11Buffer _navMask;
    private readonly ID3D11ShaderResourceView _navView;
    private uint[]? _uploadedNav;
    private readonly ID3D11Texture2D _output;
    private readonly ID3D11RenderTargetView _target;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11PixelShader _ps;
    private readonly ID3D11ComputeShader _backdrop,_reduce,_adapt,_composite;
    private sealed record Tile(uint W,uint H,ID3D11ShaderResourceView View,ID3D11UnorderedAccessView Write);
    private readonly Tile _full,_half,_quarter,_eighth,_result;
    private Tile _prev,_next;
    internal readonly uint Width,Height;
    internal readonly IGlassPresenter Presenter;
    internal long Dispatches { get; private set; }
    internal long Presents { get; private set; }
    private float _lastTime = float.NaN;
    private Vector4 _lastCoreState;

    internal HomeRenderer(uint width,uint height,bool warp,nint hwnd,Action restore)
    {
        Width=width; Height=height;
        try
        {
            _device=Own(D3D11.D3D11CreateDevice(warp?DriverType.Warp:DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,FeatureLevel.Level_11_0));
            _ctx=Own(_device.ImmediateContext);
            Presenter=Own<IGlassPresenter>(warp ? new BitmapPresenter(_device,width,height)
                : new SharedPresenter(_device,hwnd,width,height,restore));
            var bytes=Bytecode.Value;
            ID3D11ComputeShader Shader(string name)=>Own(_device.CreateComputeShader(bytes[name]));
            _backdrop=Shader("Backdrop"); _reduce=Shader("Reduce");
            _adapt=Shader("Adapt"); _composite=Shader("Composite");
            _vs=Own(_device.CreateVertexShader(bytes["VS"]));
            _ps=Own(_device.CreatePixelShader(bytes["PS"]));
            _frame=Own(_device.CreateBuffer(new BufferDescription { ByteWidth=(uint)Marshal.SizeOf<Frame>(),BindFlags=BindFlags.ConstantBuffer }));
            ID3D11Buffer Structured<T>() where T:unmanaged
            {
                uint stride=(uint)Marshal.SizeOf<T>();
                return Own(_device.CreateBuffer(new BufferDescription {
                    ByteWidth=stride*GlassScene.Limit, BindFlags=BindFlags.ShaderResource,
                    MiscFlags=ResourceOptionFlags.BufferStructured,StructureByteStride=stride }));
            }
            _navMask=Own(_device.CreateBuffer(new BufferDescription {
                ByteWidth=4 * NavGlyphs.Count, BindFlags=BindFlags.ShaderResource,
                MiscFlags=ResourceOptionFlags.BufferStructured,StructureByteStride=4 }));
            _navView=Own(_device.CreateShaderResourceView(_navMask));
            _shapes=Structured<GlassShape>(); _bounds=Structured<Vector4>();
            _faces=Own(_device.CreateShaderResourceView(_shapes));
            _boxes=Own(_device.CreateShaderResourceView(_bounds));
            Tile Make(uint w,uint h)
            {
                var tex=Own(_device.CreateTexture2D(new Texture2DDescription(Format.R16G16B16A16_Float,w,h,1,1,
                    BindFlags.ShaderResource|BindFlags.UnorderedAccess)));
                return new(w,h,Own(_device.CreateShaderResourceView(tex)),Own(_device.CreateUnorderedAccessView(tex)));
            }
            _full=Make(width,height); _half=Make(width/2,height/2);
            _quarter=Make(width/4,height/4); _eighth=Make(width/8,height/8);
            _result=Make(width,height); _prev=Make(GlassScene.Limit,1); _next=Make(GlassScene.Limit,1);
            _output=Own(_device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm,width,height,1,1,BindFlags.RenderTarget)));
            _target=Own(_device.CreateRenderTargetView(_output));
        }
        catch { Dispose(); throw; }
    }

    private void Run(ID3D11ComputeShader shader,Tile dst,uint block,params Tile?[] inputs)
    {
        _ctx.CSSetShader(shader);
        for(int i=0;i<inputs.Length;i++) _ctx.CSSetShaderResource((uint)i,inputs[i]?.View);
        _ctx.CSSetUnorderedAccessView(0,dst.Write);
        _ctx.Dispatch((dst.W+block-1)/block,(dst.H+block-1)/block,1);
        Dispatches++;
        _ctx.CSSetUnorderedAccessView(0,null);
        for(int i=0;i<inputs.Length;i++) _ctx.CSSetShaderResource((uint)i,null);
    }

    internal void Draw(GlassScene scene,float time,float scale,float corner,Vector4 flow=default,
        Vector4 navLens=default,Vector4 controlLens=default,Vector4 lensParams=default,
        Vector4 navTrack=default,uint[]? glyphs=null,Vector4 coreState=default)
    {
        if (coreState == default)
            coreState = new Vector4(0.44f, 1.0f, 0.0f, 0.0f);
        var frame=new Frame(Width,Height,scene.Count,scene.Groups,time,float.IsNaN(_lastTime)?1:0,
            scale,corner,flow,navLens,controlLens,lensParams,navTrack,coreState);
        if(glyphs != null && !ReferenceEquals(_uploadedNav,glyphs))
        {
            _ctx.UpdateSubresource<uint>(glyphs,_navMask);
            _uploadedNav=glyphs;
        }
        _ctx.UpdateSubresource(frame,_frame);
        _ctx.UpdateSubresource<GlassShape>(scene.Shapes,_shapes);
        _ctx.UpdateSubresource<Vector4>(scene.Bounds,_bounds);
        _ctx.CSSetConstantBuffer(0,_frame);
        _ctx.CSSetShaderResource(5,_faces);
        _ctx.CSSetShaderResource(6,_boxes);
        if(time!=_lastTime || coreState!=_lastCoreState)
        {
            Run(_backdrop,_full,8);
            Run(_reduce,_half,8,_full);
            Run(_reduce,_quarter,8,_half);
            Run(_reduce,_eighth,8,_quarter);
            _lastTime=time;
            _lastCoreState=coreState;
        }
        Run(_adapt,_next,8,null,null,null,_eighth,_prev);
        Run(_composite,_result,16,_full,_half,_quarter,_eighth,_next);
        (_prev,_next)=(_next,_prev);
        _ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _ctx.VSSetShader(_vs);
        _ctx.PSSetShader(_ps);
        _ctx.PSSetConstantBuffer(0,_frame);
        _ctx.PSSetShaderResource(0,_result.View);
        _ctx.PSSetShaderResource(3,_eighth.View);
        _ctx.PSSetShaderResource(7,_navView);
        _ctx.RSSetViewport(0,0,Width,Height);
        _ctx.OMSetRenderTargets(_target);
        _ctx.Draw(3,0);
        _ctx.ClearState();
        Presenter.Present(_ctx,_output);
        Presents++;
    }
    public void Dispose()
    {
        while(_resources.TryPop(out var item)) item.Dispose();
    }
}
