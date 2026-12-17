using System.Globalization;
using System.Net;
using System.Text.Json;
using XtuRemote.Core;

namespace XtuRemote.Cli;

/// <summary>Small scripting entry point over the same documented CameraClient used by the desktop application.</summary>
public static class CliApplication
{
    /// <summary>Run a command without opening a GUI. Injectable construction is for simulated tests, not a plugin system.</summary>
    /// <returns>0 success;2 usage;3 communication/protocol;4 state/readback rejection;5 uncertain acquisition/restoration;6 download failure;130 cancellation.</returns>
    public static async Task<int> RunAsync(string[] args,TextWriter output,TextWriter error,CancellationToken token=default,
        Func<CameraOptions,Action<string>,CameraClient>? factory=null)
    {
        var remaining=args.ToList();bool json=remaining.Remove("--json");string? command=null;
        void Log(string text)=>error.WriteLine(json?JsonSerializer.Serialize(new{diagnostic=text}):text);
        void Emit(object data)=>output.WriteLine(JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=!json,PropertyNamingPolicy=JsonNamingPolicy.CamelCase}));
        try
        {
            string? Option(string name)
            {
                int i=remaining.IndexOf(name);if(i<0)return null;
                if(i+1>=remaining.Count||remaining[i+1].StartsWith("--",StringComparison.Ordinal))throw new ArgumentException("Missing value for "+name);
                string value=remaining[i+1];remaining.RemoveRange(i,2);return value;
            }
            int Integer(string name,int fallback)
            {string? value=Option(name);return value is null?fallback:int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int n)?n:throw new ArgumentException("Invalid integer for "+name);}
            string address=Option("--address")??"192.168.1.1";
            if(!IPAddress.TryParse(address,out var ip)||ip.AddressFamily!=System.Net.Sockets.AddressFamily.InterNetwork)throw new ArgumentException("--address must be an IPv4 camera address.");
            var options=new CameraOptions(address,Integer("--timeout",10),Integer("--capture-timeout",180),Integer("--download-timeout",600),Integer("--port",80));
            if(options.ReadTimeoutSeconds is <1 or >120||options.CaptureTimeoutSeconds is <1 or >3600||options.TransferTimeoutSeconds is <1 or >86400||options.Port is <1 or >65535)throw new ArgumentException("Timeout/port outside supported bounds.");
            string? mode=Option("--mode");bool companions=remaining.Remove("--companions"),noCompanions=remaining.Remove("--no-companions"),rename=remaining.Remove("--rename");
            if(companions&&noCompanions)throw new ArgumentException("Choose --companions or --no-companions, not both.");
            if(remaining.Count==0||remaining[0] is "help" or "--help" or "-h"){output.WriteLine(Help);return 0;}
            command=remaining[0];remaining.RemoveAt(0);
            if(mode is not null&&command is not ("settings" or "options" or "photo" or "record" or "set" or "timelapse"))throw new ArgumentException("--mode is not used by "+command);
            if(companions&&!(command=="media"&&remaining.FirstOrDefault()=="list"))throw new ArgumentException("--companions is for media list.");
            if((noCompanions||rename)&&!(command=="media"&&remaining.FirstOrDefault()=="download"))throw new ArgumentException("--no-companions/--rename are for media download.");
            void Count(int count){if(remaining.Count!=count)throw new ArgumentException("Wrong arguments for "+command+". Run help.");}
            double Seconds(string value)=>double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out double n)&&double.IsFinite(n)&&n>0&&n<=86400?n:throw new ArgumentException("Duration must be>0 and<=86400seconds.");
            var camera=factory?.Invoke(options,Log)??new CameraClient(options,log:Log);
            switch(command)
            {
                case "identity":Count(0);Emit(await camera.IdentityAsync(token));break;
                case "status":Count(0);Emit(await camera.StatusAsync(token));break;
                case "reconcile":Count(0);Emit(await camera.ReconcileAsync(token));break;
                case "modes":Count(0);Emit(await camera.ModesAsync(token));break;
                case "settings":Count(0);Emit(await camera.SettingsAsync(mode,token));break;
                case "options":Count(1);Emit(await camera.SettingAsync(remaining[0],mode,token));break;
                case "mode":Count(1);Emit(new{accepted=await camera.SelectModeAsync(remaining[0],token),persistent=true});break;
                case "set":
                    Count(2);if(mode is not null)throw new ArgumentException("Select mode explicitly before persistent set; --mode here is not a silent mode change.");
                    var change=await camera.SetSettingAsync(remaining[0],remaining[1],token);Emit(change);return change.Matched?0:4;
                case "photo":Count(0);Emit(await camera.PhotoAsync(mode,token));break;
                case "record":
                    if(remaining.Count==0)throw new ArgumentException("record needs start, stop or timed SECONDS.");
                    switch(remaining[0])
                    {
                        case "start":Count(1);if(mode is not null)await camera.SelectModeAsync(mode,token);Emit(new{mode=await camera.StartAsync(token),recordingLeftRunning=true});break;
                        case "stop":Count(1);Emit(await camera.StopAsync(true,token));break; // The explicit CLI stop is the required user action.
                        case "timed":Count(2);Emit(await camera.TimedAsync(Seconds(remaining[1]),mode,token));break;
                        default:throw new ArgumentException("Unknown record action.");
                    }
                    break;
                case "timelapse":
                    Count(2);string tl=remaining[0] switch{"photo"=>"Timelapse Photo","video"=>"Timelapse Video",_=>throw new ArgumentException("timelapse needs photo|video SECONDS.")};
                    if(mode is not null)throw new ArgumentException("timelapse already selects its temporary mode.");
                    Emit(await camera.TimedAsync(Seconds(remaining[1]),tl,token));break;
                case "night":Count(1);Emit(await camera.TimedAsync(Seconds(remaining[0]),"Night Scene",token));break;
                case "media":
                    if(remaining.Count==0)throw new ArgumentException("media needs list or download.");
                    if(remaining[0]=="list"){Count(1);Emit(await camera.MediaAsync(companions,token));}
                    else if(remaining[0]=="download")
                    {
                        Count(3);var file=new CameraMedia(remaining[1],0);var results=new List<DownloadResult>();
                        async Task Save(CameraMedia f)
                        {
                            var progress=new TransferLogger(p=>Log(Path.GetFileName(f.Path)+$": {p.Bytes}/{p.TotalBytes} bytes"));
                            results.Add(await camera.DownloadAsync(f,remaining[2],rename,progress,token));Log("Saved original: "+results[^1].LocalPath);
                        }
                        // The requested original must succeed first. Optional lookup errors are explicit
                        // warnings, not missing-file claims. Actual selected/confirmed-file transfer errors
                        // remain failures, and caller cancellation must never be downgraded.
                        await Save(file);
                        CameraMedia[] available=[];
                        if(!noCompanions)
                        {
                            try{available=await camera.CompanionsAsync(file,token);}
                            catch(IOException e) when(!token.IsCancellationRequested)
                            {
                                string warning="Optional companion lookup incomplete for "+file.Path+"; original saved and verified. Companion presence remains unknown. "+e.Message;
                                error.WriteLine(json?JsonSerializer.Serialize(new{warning,stage="companions",cameraPath=file.Path}):"Warning: "+warning);
                            }
                        }
                        try{foreach(var companion in available)await Save(companion);}
                        catch(IOException){Emit(results);throw;}
                        Emit(results);
                    }
                    else throw new ArgumentException("Unknown media command.");
                    break;
                case "preview":
                    Count(1);if(remaining[0]!="url")throw new ArgumentException("Use preview url; playback is provided by the GUI or your RTSP player.");
                    if(json)Emit(new{url=camera.PreviewUrl});else output.WriteLine(camera.PreviewUrl);break;
                default:throw new ArgumentException("Unknown command: "+command+". Run help.");
            }
            return 0;
        }
        catch(Exception e)
        {
            int code=token.IsCancellationRequested?130:e switch{ArgumentException=>2,CameraStateException or CameraRejectedException=>4,AmbiguousOperationException=>5,_=>command=="media"&&args.Contains("download")?6:3};
            if(json)error.WriteLine(JsonSerializer.Serialize(new{error=e.Message,type=e.GetType().Name,exitCode=code}));
            else error.WriteLine($"Error[{code}]: {e.Message}");
            return code;
        }
    }
    sealed class TransferLogger(Action<TransferProgress> report) : IProgress<TransferProgress>
    {
        readonly System.Diagnostics.Stopwatch watch=System.Diagnostics.Stopwatch.StartNew();
        public void Report(TransferProgress value){if(watch.Elapsed.TotalSeconds>=1||value.Bytes==value.TotalBytes){report(value);watch.Restart();}}
    }
    /// <summary>Offline command descriptions. No camera/network access occurs for help or preview url.</summary>
    public const string Help="""
        XTU Remote — unofficial as-is research prototype
        XtuRemote.Cli [global options] COMMAND

        identity                          Camera identity and firmware
        status                            Mode/state, battery/charging and storage
        reconcile                         Confirm idle/stable catalog after an uncertain operation
        modes                             All reported modes; verified-operation flag
        settings [--mode MODE]            Actual mode menu (inactive snapshot may be stale)
        options NAME [--mode MODE]        Current value and currently advertised choices
        mode MODE                         Select verified mode; persistent
        set NAME VALUE                    Persistent setting; full readback/dependent changes
        photo [--mode MODE]               Single still/RAW/Long Exposure; optional temporary mode
        record start [--mode MODE]        Start; intentionally leave recording/mode running
        record stop                       Explicitly stop current verified recording (even external)
        record timed SECONDS [--mode MODE] Start/stop/verify; temporary mode restored if safe
        timelapse photo|video SECONDS      Native time-lapse; temporary mode
        night SECONDS                     Verified Night Scene video command; temporary mode
        media list [--companions]          Paginated originals; optional hidden companion probes
        media download SD_PATH DIRECTORY  Original bytes + available DNG/GCSV companions
                      [--no-companions] [--rename]
        preview url                       Print verified RTSP endpoint without playback
        help                              This help; no camera access

        Globals: --address 192.168.1.1 --timeout 10 --capture-timeout 180
                 --download-timeout 600 --json (compact JSON; diagnostics on stderr)
        Ctrl+C cancels waiting/transfers. A sent photo may continue. Never retrigger an unknown outcome.
        Timed recordings attempt bounded OWNED stop cleanup; start intentionally leaves recording running.
        Preview is not native original quality. No deletion, format, factory reset or network changes.

        Examples:
          XtuRemote.Cli status --json
          XtuRemote.Cli options Resolution
          XtuRemote.Cli mode "Normal Photo"
          XtuRemote.Cli set Resolution "12MP HDR(4:3)"
          XtuRemote.Cli photo --mode "Raw Photo"
          XtuRemote.Cli record timed 10 --mode "Normal Video"
          XtuRemote.Cli timelapse photo 90
          XtuRemote.Cli media download sd/DCIM/100XTUDV/RAWP0001.JPG .\photos --rename
        """;
}
