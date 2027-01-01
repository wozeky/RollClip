using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Vortice.Direct3D11;
using Vortice.DXGI;
using D9=Vortice.Direct3D9;

namespace RollClip.App;

internal sealed class BitmapPresenter : IGlassPresenter
{
    private readonly ID3D11Texture2D _read;
    private readonly WriteableBitmap _bitmap;
    public ImageSource Source => _bitmap;
    public BitmapPresenter(ID3D11Device device,uint width,uint height)
    {
        _bitmap=new((int)width,(int)height,96,96,PixelFormats.Pbgra32,null);
        _read=device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm,width,height,1,1,
            BindFlags.None,ResourceUsage.Staging,CpuAccessFlags.Read));
    }
    public void Present(ID3D11DeviceContext ctx,ID3D11Texture2D output)
    {
        ctx.CopyResource(_read,output);
        var map=ctx.Map(_read,0,MapMode.Read,Vortice.Direct3D11.MapFlags.None);
        try
        {
            var rect=new Int32Rect(0,0,_bitmap.PixelWidth,_bitmap.PixelHeight);
            _bitmap.WritePixels(rect,map.DataPointer,checked((int)map.RowPitch*rect.Height),(int)map.RowPitch);
        }
        finally { ctx.Unmap(_read,0); }
    }
    public void Dispose()=>_read.Dispose();
}

internal sealed class SharedPresenter : IGlassPresenter
{
    private readonly D3DImage _image=new();
    private readonly Action _restore;
    private readonly Stack<IDisposable> _resources=new();
    private T Own<T>(T value) where T:IDisposable { _resources.Push(value); return value; }
    private readonly D9.IDirect3DSurface9 _surface;
    private readonly ID3D11Texture2D _shared;
    private readonly ID3D11Query _fence;
    private readonly Int32Rect _dirty;
    public ImageSource Source=>_image;

    public SharedPresenter(ID3D11Device device,nint hwnd,uint w,uint h,Action restore)
    {
        _restore=restore;
        _dirty=new(0,0,(int)w,(int)h);
        try
        {
            using var dxgi=device.QueryInterface<IDXGIDevice>();
            using var adapter=dxgi.GetAdapter();
            var luid=adapter.Description.Luid;
            var nine=Own(D9.D3D9.Direct3DCreate9Ex());
            uint index=0;
            while(index<nine.AdapterCount &&
                Bits(nine.GetAdapterLuid(index))!=Bits(luid)) index++;
            if(index==nine.AdapterCount) throw new InvalidOperationException("No matching 9Ex adapter");
            var legacy=Own(nine.CreateDeviceEx(index,D9.DeviceType.Hardware,hwnd,
                D9.CreateFlags.Multithreaded|D9.CreateFlags.FpuPreserve|D9.CreateFlags.HardwareVertexProcessing,
                new D9.PresentParameters { Windowed=true,DeviceWindowHandle=hwnd,SwapEffect=D9.SwapEffect.Discard,
                    BackBufferWidth=1,BackBufferHeight=1,BackBufferCount=1 }));
            nint handle=0;
            var texture=Own(legacy.CreateTexture(w,h,1,D9.Usage.RenderTarget,D9.Format.A8R8G8B8,D9.Pool.Default,ref handle));
            _surface=Own(texture.GetSurfaceLevel(0));
            _shared=Own(device.OpenSharedResource<ID3D11Texture2D>(handle));
            _fence=Own(device.CreateQuery(QueryType.Event));
            _image.IsFrontBufferAvailableChanged+=FrontChanged;
        }
        catch { Release(); throw; }
    }
    private static long Bits<T>(T value) where T:unmanaged => Unsafe.BitCast<T,long>(value);
    private void FrontChanged(object sender,DependencyPropertyChangedEventArgs e)
    {
        if(_image.IsFrontBufferAvailable) _restore();
    }
    public void Present(ID3D11DeviceContext ctx,ID3D11Texture2D output)
    {
        if(!_image.IsFrontBufferAvailable) return;
        if(!_image.TryLock(new Duration(TimeSpan.FromMilliseconds(40))))
            throw new TimeoutException("D3DImage busy");
        try
        {
            ctx.CopyResource(_shared,output);
            ctx.End(_fence);
            ctx.Flush();
            var sw=Stopwatch.StartNew();
            while(!ctx.GetData<int>(_fence,out int ready)||ready==0)
            {
                if(sw.ElapsedMilliseconds>80) throw new TimeoutException("D3D11 shared surface unavailable");
                Thread.Yield();
            }
            _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9,_surface.NativePointer);
            _image.AddDirtyRect(_dirty);
        }
        finally { _image.Unlock(); }
    }
    private void Release() { while(_resources.TryPop(out var item)) item.Dispose(); }
    public void Dispose()
    {
        _image.IsFrontBufferAvailableChanged-=FrontChanged;
        _image.Lock();
        try { _image.SetBackBuffer(D3DResourceType.IDirect3DSurface9,IntPtr.Zero); }
        finally { _image.Unlock(); Release(); }
    }
}
