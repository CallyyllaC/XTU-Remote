using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Collections.Concurrent;

[assembly:InternalsVisibleTo("XtuRemote.Tests")]
namespace XtuRemote.Desktop;

/// <summary>Owns an external FFmpeg process for the verified RTSP stream; no native SDK/video decoder is implemented here.</summary>
/// <remarks>RTSP path/720p preview were physically verified previously. Acquisition coexistence in this application is
/// pending hardware acceptance; the GUI conservatively pauses preview around native changes/captures by default.
/// FFmpeg decodes RTSP and writes bounded BMP display frames; native acquisition/download files are never re-encoded.</remarks>
public sealed class PreviewPlayer : IAsyncDisposable
{
    readonly Func<string,string,ProcessStartInfo> buildStart;
    readonly SemaphoreSlim lifecycle=new(1,1);
    CancellationTokenSource? lifetime;
    Task? worker;
    Process? process;
    long lastFrame;
    string state="Stopped";
    /// <summary>Fresh BMP bytes for display only. The GUI keeps just the latest frame, avoiding an unbounded UI queue.</summary>
    public event Action<byte[]>? Frame;
    /// <summary>Connecting/live/stalled/unavailable/stopped messages, raised on the worker thread.</summary>
    public event Action<string>? StateChanged;
    /// <summary>Latest descriptive status. A still image is not evidence that a stream is live.</summary>
    public string State=>Volatile.Read(ref state);
    /// <summary>True only while the owned playback task is active.</summary>
    public bool IsRunning=>worker is {IsCompleted:false};
    /// <summary>False after three seconds without a decoded frame, even before the process I/O timeout expires.</summary>
    public bool IsLive=>IsRunning&&Interlocked.Read(ref lastFrame)!=0&&Stopwatch.GetElapsedTime(Interlocked.Read(ref lastFrame)).TotalSeconds<3;
    /// <summary>Create a normal external-player supervisor. The executable is supplied by the operator, not bundled.</summary>
    public PreviewPlayer():this(BuildStart){}
    internal PreviewPlayer(Func<string,string,ProcessStartInfo> buildStart){this.buildStart=buildStart;}

    // TCP interleaving and the documented RTSP socket timeout avoid UDP routing ambiguity.
    // Arguments use ArgumentList, not a shell command; paths/addresses cannot inject shell operations.
    static ProcessStartInfo BuildStart(string executable,string url)
    {
        var info=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        string[] args=["-hide_banner","-loglevel","warning","-nostdin","-rtsp_transport","tcp","-timeout","5000000","-i",url,"-an","-vf","fps=15,scale=960:-2","-pix_fmt","bgr24","-c:v","bmp","-f","image2pipe","pipe:1"];
        foreach(var a in args)info.ArgumentList.Add(a);return info;
    }

    /// <summary>Start independent preview supervision, with up to three bounded connection attempts.</summary>
    /// <remarks>Returns after scheduling, not after claiming a live frame. Missing executable fails explicitly.
    /// No camera CGI mutation occurs. Native mode transitions may interrupt the stream and require a fresh process.</remarks>
    public async Task StartAsync(string executable,string url)
    {
        await lifecycle.WaitAsync();
        try
        {
            await StopImpl();if(!File.Exists(executable))throw new FileNotFoundException("Choose an existing ffmpeg.exe for RTSP preview.");
            if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme!="rtsp")throw new ArgumentException("Preview needs an RTSP URL.");
            lifetime=new();Interlocked.Exchange(ref lastFrame,0);SetState("Connecting preview…");worker=Run(executable,url,lifetime.Token);
        }
        finally{lifecycle.Release();}
    }
    void SetState(string value){Volatile.Write(ref state,value);StateChanged?.Invoke(value);}
    async Task Run(string executable,string url,CancellationToken token)
    {
        for(int attempt=0;attempt<3&&!token.IsCancellationRequested;attempt++)
        {
            var errors=new ConcurrentQueue<string>();
            try
            {
                SetState(attempt==0?"Connecting preview…":"Reconnecting preview (attempt "+(attempt+1)+"/3)…");
                using var child=new Process{StartInfo=buildStart(executable,url)};process=child;
                if(!child.Start())throw new IOException("Preview process did not start.");
                Task drain=DrainErrors(child,errors,token);
                try
                {
                    while(!token.IsCancellationRequested)
                    {
                        using var frameDeadline=CancellationTokenSource.CreateLinkedTokenSource(token);frameDeadline.CancelAfter(TimeSpan.FromSeconds(8));
                        byte[] bytes=await ReadBmpAsync(child.StandardOutput.BaseStream,frameDeadline.Token);
                        Interlocked.Exchange(ref lastFrame,Stopwatch.GetTimestamp());Frame?.Invoke(bytes);
                        if(State!="Live preview (display only)")SetState("Live preview (display only)");
                    }
                }
                finally
                {
                    Kill(child);using var exit=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    try{await child.WaitForExitAsync(exit.Token);}catch(OperationCanceledException){}
                    try{await drain.WaitAsync(TimeSpan.FromSeconds(2));}catch(OperationCanceledException){}catch(TimeoutException){}
                }
            }
            catch(Exception e) when(e is IOException or OperationCanceledException or System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                Interlocked.Exchange(ref lastFrame,0);
                if(!token.IsCancellationRequested)SetState("Preview unavailable/stalled: "+e.Message+ (errors.Count>0?" | "+errors.Last():""));
            }
            finally{process=null;}
            if(!token.IsCancellationRequested&&attempt<2)
                try{await Task.Delay(TimeSpan.FromSeconds(attempt+1),token);}catch(OperationCanceledException){}
        }
        if(!token.IsCancellationRequested)SetState("Preview unavailable after3 attempts — Start Preview to retry.");
    }
    static async Task DrainErrors(Process child,ConcurrentQueue<string> errors,CancellationToken token)
    {
        try
        {
            while(await child.StandardError.ReadLineAsync(token) is string line)
            {if(errors.Count>=8)errors.TryDequeue(out _);errors.Enqueue(line.Length>400?line[..400]:line);}
        }
        catch(OperationCanceledException){}catch(IOException){}
    }
    static void Kill(Process p){try{if(!p.HasExited)p.Kill(true);}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){} }

    // This is frame-length validation, not a BMP/video decoder. Windows Image.FromStream performs image decoding.
    // Reject unbounded/malformed frames before allocation; EOF/timeout explicitly invalidates liveness.
    internal static async Task<byte[]> ReadBmpAsync(Stream source,CancellationToken token)
    {
        byte[] head=new byte[14];await source.ReadExactlyAsync(head,token);
        int length=BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(2,4));
        if(head[0]!='B'||head[1]!='M'||length is <54 or >8*1024*1024)throw new IOException("Preview supplied an invalid/unbounded BMP frame.");
        byte[] frame=new byte[length];head.CopyTo(frame,0);await source.ReadExactlyAsync(frame.AsMemory(14),token);
        int width=BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(18,4)),height=BinaryPrimitives.ReadInt32LittleEndian(frame.AsSpan(22,4));
        if(width is <1 or >4096 || height is 0 or < -4096 or >4096 || (long)width*Math.Abs((long)height)>3000000)
            throw new IOException("Preview BMP dimensions exceed bounded display limits.");
        return frame;
    }

    /// <summary>Cancel playback, kill the owned decoder process tree and release pipes; no camera recording is stopped.</summary>
    public async Task StopAsync()
    {
        await lifecycle.WaitAsync();try{await StopImpl();}finally{lifecycle.Release();}
    }
    async Task StopImpl()
    {
        lifetime?.Cancel();var child=process;if(child is not null)Kill(child);
        if(worker is not null)try{await worker.WaitAsync(TimeSpan.FromSeconds(5));}catch(OperationCanceledException){}catch(TimeoutException){}
        lifetime?.Dispose();lifetime=null;worker=null;Interlocked.Exchange(ref lastFrame,0);SetState("Preview stopped");
    }
    /// <summary>Release external playback resources at application shutdown.</summary>
    public async ValueTask DisposeAsync()=>await StopAsync();
}
