using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Media.Core;
using MediaPlayer = Windows.Media.Playback.MediaPlayer;

namespace OrganizadorArchivos;

/// <summary>
/// Reproductor de video y audio con el motor moderno de Windows (el de la app «Películas y TV»).
/// El MediaElement de WPF usa el Windows Media Player antiguo: no abre .webm, deja mudas algunas
/// grabaciones y en los audios empezados en pausa no informa la duración ni el avance.
/// Es una imagen normal de WPF: cada cuadro se copia a ella, así que se puede poner algo encima.
/// </summary>
public sealed class VideoPlayer : Image
{
    MediaPlayer? player;
    MediaSource? source;
    FrameCopier? frames;
    int session; // cambia con cada archivo: descarta avisos atrasados del anterior
    bool muted;

    public event Action? Opened;
    public event Action? Ended;
    public event Action? Failed;

    public VideoPlayer() => Stretch = Stretch.Uniform;

    public bool HasMedia => player != null;

    /// <summary>Duración (cero mientras no se sepa).</summary>
    public TimeSpan Duration => player?.PlaybackSession.NaturalDuration ?? TimeSpan.Zero;

    public TimeSpan Position
    {
        get => player?.PlaybackSession.Position ?? TimeSpan.Zero;
        set { if (player != null) player.PlaybackSession.Position = value; }
    }

    public bool IsMuted
    {
        get => muted;
        set { muted = value; if (player != null) player.IsMuted = value; }
    }

    double volume = 0.5;
    public double Volume
    {
        get => volume;
        set { volume = value; if (player != null) player.Volume = value; }
    }

    public void Play() => player?.Play();
    public void Pause() => player?.Pause();

    /// <summary>Abre el archivo; en pausa se ve el primer cuadro.</summary>
    public async void Open(string path, bool play)
    {
        Close();
        int id = session;
        var p = new MediaPlayer { AutoPlay = play, IsMuted = muted, Volume = volume, IsVideoFrameServerEnabled = true };
        p.CommandManager.IsEnabled = false; // sin el recuadro de «reproduciendo» de Windows
        player = p;
        var copier = frames = new FrameCopier(this);

        // Los avisos llegan en otros hilos: pasan al de la ventana y solo valen si sigue el mismo archivo
        void OnUi(Action a) => Dispatcher.BeginInvoke(() => { if (id == session) a(); });
        p.MediaOpened += (_, _) => OnUi(() => Opened?.Invoke());
        p.MediaEnded += (_, _) => OnUi(() => Ended?.Invoke());
        p.MediaFailed += (_, _) => OnUi(() => Failed?.Invoke());
        p.VideoFrameAvailable += (s, _) => copier.Copy(s);

        try
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            if (id != session) return; // ya se eligió otro archivo
            source = MediaSource.CreateFromStorageFile(file);
            p.Source = source;
        }
        catch { if (id == session) Failed?.Invoke(); }
    }

    /// <summary>Detiene todo y suelta el archivo.</summary>
    public void Close()
    {
        session++;
        frames?.Dispose();
        frames = null;
        Source = null;
        if (player is { } p)
        {
            player = null;
            p.Pause();
            p.Source = null;
            source?.Dispose();
            source = null;
            p.Dispose();
        }
    }

    /// <summary>Copia los cuadros del reproductor (tarjeta gráfica) a la imagen de WPF.</summary>
    sealed unsafe class FrameCopier(VideoPlayer owner) : IDisposable
    {
        readonly object gate = new();
        readonly int maxW = Math.Max(1920, (int)(SystemParameters.PrimaryScreenWidth * VisualTreeHelper.GetDpi(owner).DpiScaleX));
        readonly int maxH = Math.Max(1080, (int)(SystemParameters.PrimaryScreenHeight * VisualTreeHelper.GetDpi(owner).DpiScaleY));
        bool closed;
        bool pending; // hay un cuadro esperando a que la ventana lo pinte
        int width, height;
        byte[] pixels = [];
        IntPtr device, context, target, staging;
        IDirect3DSurface? surface;
        WriteableBitmap? bitmap;

        public void Copy(MediaPlayer p)
        {
            lock (gate)
            {
                if (closed) return;
                try
                {
                    int w = (int)p.PlaybackSession.NaturalVideoWidth, h = (int)p.PlaybackSession.NaturalVideoHeight;
                    if (w <= 0 || h <= 0) return;
                    // Los videos más grandes que la pantalla se reducen en la tarjeta gráfica
                    double k = Math.Min(1, Math.Min((double)maxW / w, (double)maxH / h));
                    Prepare(Math.Max(1, (int)Math.Round(w * k)), Math.Max(1, (int)Math.Round(h * k)));

                    p.CopyFrameToVideoSurface(surface);
                    D3D.CopyResource(context, staging, target);
                    var map = D3D.Map(context, staging);
                    int stride = width * 4;
                    fixed (byte* dst = pixels)
                        for (int y = 0; y < height; y++)
                            Buffer.MemoryCopy((byte*)map.Data + (long)y * map.RowPitch, dst + (long)y * stride, stride, stride);
                    D3D.Unmap(context, staging);
                }
                catch { FreeGraphics(); return; } // p. ej. se reinició la tarjeta gráfica: se rehace en el próximo cuadro

                if (pending) return; // la ventana va atrasada: pintará este cuadro, que es el más nuevo
                pending = true;
            }
            owner.Dispatcher.BeginInvoke(DispatcherPriority.Render, Present);
        }

        void Present()
        {
            lock (gate)
            {
                pending = false;
                if (closed || width == 0) return;
                if (bitmap == null || bitmap.PixelWidth != width || bitmap.PixelHeight != height)
                    owner.Source = bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                bitmap.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
            }
        }

        void Prepare(int w, int h)
        {
            if (surface != null && w == width && h == height) return;
            FreeGraphics();
            (device, context) = D3D.CreateDevice();
            target = D3D.CreateTexture(device, w, h, staging: false);
            staging = D3D.CreateTexture(device, w, h, staging: true);
            surface = D3D.ToSurface(target);
            pixels = new byte[w * h * 4];
            (width, height) = (w, h);
        }

        void FreeGraphics()
        {
            surface?.Dispose();
            surface = null;
            foreach (var p in new[] { staging, target, context, device })
                if (p != IntPtr.Zero) Marshal.Release(p);
            staging = target = context = device = IntPtr.Zero;
            width = height = 0;
        }

        public void Dispose()
        {
            lock (gate) { closed = true; FreeGraphics(); }
        }
    }

    /// <summary>Lo mínimo de Direct3D 11 para recibir cuadros (sin bibliotecas adicionales).</summary>
    static unsafe class D3D
    {
        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, IntPtr levels, uint count,
            uint sdk, out IntPtr device, IntPtr level, out IntPtr context);

        [DllImport("d3d11.dll")]
        static extern int CreateDirect3D11SurfaceFromDXGISurface(IntPtr dxgi, out IntPtr surface);

        [StructLayout(LayoutKind.Sequential)]
        struct TextureDesc { public uint Width, Height, Mips, Array, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }

        [StructLayout(LayoutKind.Sequential)]
        public struct Mapped { public IntPtr Data; public uint RowPitch, DepthPitch; }

        static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);
        static void* Method(IntPtr obj, int index) => (*(void***)obj)[index];

        public static (IntPtr Device, IntPtr Context) CreateDevice()
        {
            const uint bgra = 0x20, sdk = 7;
            IntPtr dev, ctx;
            // 1 = tarjeta gráfica; 5 = por software, si no hay una que sirva
            if (D3D11CreateDevice(0, 1, 0, bgra, 0, 0, sdk, out dev, 0, out ctx) < 0)
                Check(D3D11CreateDevice(0, 5, 0, bgra, 0, 0, sdk, out dev, 0, out ctx));
            // El reproductor también usa este dispositivo desde sus propios hilos
            var iid = new Guid("9B7E4E00-342C-4106-A19F-4F2704F689F0"); // ID3D11Multithread
            if (Marshal.QueryInterface(ctx, in iid, out var mt) >= 0)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Method(mt, 5))(mt, 1);
                Marshal.Release(mt);
            }
            return (dev, ctx);
        }

        public static IntPtr CreateTexture(IntPtr device, int w, int h, bool staging)
        {
            var d = new TextureDesc
            {
                Width = (uint)w, Height = (uint)h, Mips = 1, Array = 1, Samples = 1,
                Format = 87,                    // B8G8R8A8
                Usage = staging ? 3u : 0u,      // staging: se puede leer desde el procesador
                Bind = staging ? 0u : 0x28u,    // destino de dibujo + textura
                Cpu = staging ? 0x20000u : 0u,  // lectura
            };
            IntPtr tex;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, TextureDesc*, void*, IntPtr*, int>)Method(device, 5))(device, &d, null, &tex));
            return tex;
        }

        public static IDirect3DSurface ToSurface(IntPtr texture)
        {
            var iid = new Guid("CAFCB56C-6AC3-4889-BF47-9E23BBD260EC"); // IDXGISurface
            Check(Marshal.QueryInterface(texture, in iid, out var dxgi));
            try
            {
                Check(CreateDirect3D11SurfaceFromDXGISurface(dxgi, out var abi));
                try { return WinRT.MarshalInspectable<IDirect3DSurface>.FromAbi(abi); }
                finally { Marshal.Release(abi); }
            }
            finally { Marshal.Release(dxgi); }
        }

        public static void CopyResource(IntPtr ctx, IntPtr dst, IntPtr src) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Method(ctx, 47))(ctx, dst, src);

        public static Mapped Map(IntPtr ctx, IntPtr res)
        {
            Mapped m;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, Mapped*, int>)Method(ctx, 14))(ctx, res, 0, 1, 0, &m));
            return m;
        }

        public static void Unmap(IntPtr ctx, IntPtr res) =>
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Method(ctx, 15))(ctx, res, 0);
    }
}
