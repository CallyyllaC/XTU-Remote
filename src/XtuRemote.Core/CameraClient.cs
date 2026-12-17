using System.Diagnostics;
using System.Globalization;

namespace XtuRemote.Core;

/// <summary>Native XTU HTTP operations shared by GUI/CLI. No benchmarks, preview decoding or proprietary SDK dependency.</summary>
/// <remarks>Endpoint behaviour below was physically verified on S7 Pro Max firmware20.8.6.1.20261119.G.
/// This refactored application still needs its own hardware acceptance. One controller should own the camera;
/// another application can change state outside this process's operation gate. HTTP is unencrypted camera-LAN traffic.</remarks>
public sealed class CameraClient
{
    readonly CameraOptions options;
    readonly ICameraTransport transport;
    readonly Action<string>? log;
    readonly SemaphoreSlim gate=new(1,1);
    OwnedRecording? owned;
    volatile bool uncertain;
    sealed record OwnedRecording(string Mode,HashSet<string> Before,Dictionary<string,string> Settings);
    static readonly HashSet<string> VerifiedModes=["Normal Video","Normal Photo","Raw Photo","Long Exposure","Timelapse Photo","Timelapse Video","Night Scene"];
    static readonly HashSet<string> Writable=["Resolution","Gyro EIS","Segment","Audio","HDR","Field of View","VideoEncode","Pre-Recording","Meter Mode","Exposure","Shutter","ISO","AWB","Scene Mode","Sharpness","Image Quality","Filter","brightness","Contrast","Saturation","EIS Anti-Blur","X-Log","Time Lapse"];

    /// <summary>Create a direct native camera client; an injected transport supports deterministic simulated tests.</summary>
    public CameraClient(CameraOptions options,ICameraTransport? transport=null,Action<string>? log=null)
    {this.options=options;this.transport=transport??new HttpCameraTransport(options);this.log=log;}
    /// <summary>Only the observed idle→start attempt establishes ownership. Existing recording on connection is not owned.</summary>
    public bool OwnsRecording=>owned is not null;
    /// <summary>A sent acquisition/cleanup is uncertain; new mutations are blocked until explicit reconciliation.</summary>
    public bool NeedsReconciliation=>uncertain;
    /// <summary>True while a serialized HTTP operation is in progress; the independent preview may continue or be paused by UI.</summary>
    public bool IsBusy=>gate.CurrentCount==0;
    /// <summary>The physically verified preview URL, without invoking playback or altering network configuration.</summary>
    public string PreviewUrl=>options.PreviewUrl;

    async Task<T> Exclusive<T>(Func<Task<T>> action,CancellationToken token)
    {
        if(!await gate.WaitAsync(0,token))throw new CameraStateException("Another camera operation is in progress; cancel/wait before issuing a conflicting command.");
        try{return await action();}finally{gate.Release();}
    }
    /// <summary>Encode CGI parameters without shell/string injection; photo/record retain the observed?&amp; prefix.</summary>
    /// <remarks>HTTP GET alone does not imply read-only: callers keep mutating endpoints on the single-shot Write path.</remarks>
    static string Query(string endpoint,(string Key,string Value)[] parameters)=>"/cgi-bin/hi3510/"+endpoint+".cgi"+
        (parameters.Length==0?"":(endpoint is "photo" or "record"?"?&":"?")+string.Join('&',parameters.Select(p=>Uri.EscapeDataString(p.Key)+"="+Uri.EscapeDataString(p.Value))));

    // Read-only retry is bounded to ONE retry. Rejections such as-2222 are configuration facts, not transient faults.
    /// <summary>Read one named CGI endpoint and parse its bounded var/array body; retry a transient read once.</summary>
    /// <remarks>Parameters are URI-encoded. Camera-reported rejection is final. Caller cancellation/outer completion
    /// deadline wins; a slow long exposure may make status temporarily unreadable. This is never used to send mutations.</remarks>
    async Task<CgiReply> Read(string endpoint,CancellationToken token,params (string,string)[] parameters)
    {
        for(int attempt=0;;attempt++)
        {
            try{return CgiReply.Parse(await transport.GetAsync(Query(endpoint,parameters),options.ReadTimeoutSeconds,token));}
            catch(IOException e) when(e is not CameraRejectedException && attempt==0 && !token.IsCancellationRequested)
            {log?.Invoke(endpoint+": read failed; retrying once. "+e.Message);await Task.Delay(250,token);}
        }
    }
    // Mutation is deliberately SINGLE-SHOT, including a missing/unknown acknowledgement.
    // Callers reconcile setting/mode state or catalog files instead of replaying an acquisition.
    /// <summary>Single-shot set/photo/record GET; only observedSuccess/SvrFuncResult0 acknowledges receipt.</summary>
    /// <remarks>Timeout, empty body or disconnect after sending cannot prove failure. Setting/mode callers read back;
    /// acquisition callers inspect state/catalog. No retry or implicit replacement trigger occurs.</remarks>
    async Task Write(string endpoint,CancellationToken token,int timeout,params (string,string)[] parameters)
    {
        var reply=CgiReply.Parse(await transport.GetAsync(Query(endpoint,parameters),timeout,token));
        if(!reply.Acknowledged)throw new CameraException(endpoint+": no known Success acknowledgement; outcome must be read back, not retried.");
    }
    /// <summary>Read getcurworkmode's workmode field; independent mode readback verifies setcurworkmode.</summary>
    async Task<string> CurrentMode(CancellationToken t)=>(await Read("getcurworkmode",t)).Required("workmode");
    /// <summary>Read getprimarymenuitem with explicit-workmode. Item/cur must align; never reuse another mode's snapshot.</summary>
    async Task<Dictionary<string,string>> Menu(string mode,CancellationToken t)=>(await Read("getprimarymenuitem",t,("-workmode",mode))).Menu();
    /// <summary>Read getcurallinfo's mode/state/pasttime without additional menu traffic during acquisition.</summary>
    async Task<Dictionary<string,string>> State(CancellationToken t)=>(await Read("getcurallinfo",t)).Values;
    /// <summary>Gate mutations using confirmed idle21; other states or a local uncertain trigger require reconciliation.</summary>
    async Task RequireIdle(CancellationToken t)
    {if(uncertain)throw new CameraStateException("Prior acquisition outcome is uncertain. Explicitly reconcile state/catalog before another mutation.");var state=await State(t);if(!state.TryGetValue("state",out var value)||value!="21")throw new CameraStateException("Camera is not confirmed idle21; an existing recording/acquisition will not be interrupted.");}
    static void Verified(string mode){if(!VerifiedModes.Contains(mode))throw new CameraStateException("Acquisition/mutation is not verified for mode: "+mode);}
    static string Canonical(string name,string value)=>name=="Resolution"?value switch{"4K25S"=>"4K25 SuperView","1080P25S"=>"1080P25 SuperView",_=>value}:value;

    /// <summary>GET getdeviceattr.cgi: name/model/softversion and other device-reported identity strings.</summary>
    /// <remarks>No parameters. Response uses var assignments. Firmware mismatch is compatibility uncertainty, not a new guarantee.
    /// Device identifiers are returned locally; this utility does not upload telemetry.</remarks>
    public Task<Dictionary<string,string>> IdentityAsync(CancellationToken token=default)=>Exclusive(async()=>
    {var r=await Read("getdeviceattr",token);r.Required("name");r.Required("softversion");return r.Values;},token);

    /// <summary>GET getcurallinfo/getbatterycapacity/getsdstate: mode/state/pasttime, capacity/charge/ac and SD units.</summary>
    /// <remarks>Observed state21=idle,20=recording. Capacity is a coarse camera report, not a battery endurance estimate.
    /// A failed component makes the status request fail explicitly rather than preserving stale connected information.</remarks>
    public Task<CameraStatus> StatusAsync(CancellationToken token=default)=>Exclusive(()=>StatusImpl(token),token);
    /// <summary>Compose getcurallinfo, getbatterycapacity and getsdstate without guessing missing fields.</summary>
    /// <remarks>Busy native acquisition can temporarily block HTTP; callers show unavailable status rather than stale success.</remarks>
    async Task<CameraStatus> StatusImpl(CancellationToken token)
    {
        var s=await Read("getcurallinfo",token);var battery=await Read("getbatterycapacity",token);var sd=await Read("getsdstate",token);
        return new(s.Required("mode"),s.Required("state"),s.Values.GetValueOrDefault("pasttime",""),battery.Values,sd.Values);
    }

    /// <summary>Explicit read-only reconciliation using getcurallinfo and two stable paginated catalog snapshots.</summary>
    /// <remarks>Idle21 plus stable originals clears the local mutation latch, but does not prove a missing trigger never
    /// executed. Recording20 stays owned only if this process started it; use explicit stop. Unknown state never clears
    /// uncertainty. A new CLI process cannot remember another process's uncertainty; inspect outcomes before triggering.</remarks>
    public Task<CameraStatus> ReconcileAsync(CancellationToken token=default)=>Exclusive(async()=>
    {
        var status=await StatusImpl(token);
        if(!status.IsIdle)throw new CameraStateException("Reconciliation found non-idle state "+status.State+"; stop explicitly or wait for acquisition completion.");
        var before=await Catalog(null,token);await Task.Delay(400,token);var after=await Catalog(null,token);
        string Signature(CameraMedia[] rows)=>string.Join('|',rows.OrderBy(r=>r.Path).Select(r=>r.Path+":"+r.Size));
        if(Signature(before)!=Signature(after))throw new CameraStateException("Catalog is still changing; reconciliation did not clear uncertainty.");
        if((await State(token)).GetValueOrDefault("state")!="21")throw new CameraStateException("Camera left idle during reconciliation.");
        uncertain=false;owned=null;log?.Invoke("Idle/stable catalog confirmed. This does not prove an earlier uncertain trigger did not execute.");return status;
    },token);

    /// <summary>GET getallworkmode.cgi; photo/video are comma-separated native-mode names.</summary>
    /// <remarks>All reported modes are listed; only the seven previously verified modes can be selected/acquired here.
    /// A reported option is not sufficient evidence for an untested trigger. No protocol rediscovery is attempted.</remarks>
    public Task<CameraMode[]> ModesAsync(CancellationToken token=default)=>Exclusive(async()=>
    {var r=await Read("getallworkmode",token);return (r.Required("photo")+","+r.Required("video")).Split(',').Distinct().Select(m=>new CameraMode(m,VerifiedModes.Contains(m))).ToArray();},token);

    /// <summary>GET getprimarymenuitem.cgi?-workmode=MODE: parallel item/cur setting lists for that mode.</summary>
    /// <remarks>Mode defaults to actual current mode. This is a fresh read, not a union of modes. Inactive mode snapshots
    /// may be inconsistent until selected; use active-mode readback for mutation decisions. No System writes are exposed.</remarks>
    public Task<Dictionary<string,string>> SettingsAsync(string? mode=null,CancellationToken token=default)=>Exclusive(async()=>await Menu(mode??await CurrentMode(token),token),token);

    /// <summary>GET getsecondmenuitem.cgi with -workmode and -name; item lists options and value is actual selection.</summary>
    /// <remarks>HDR changes Resolution labels/options;720p,1080p50/SuperView can hideHDR.50MP restrictsShutter toAuto.
    /// Timelapse Photo may advertise long choices yet revert toAuto; only post-write readback establishes acceptance.</remarks>
    public Task<CameraSetting> SettingAsync(string name,string? mode=null,CancellationToken token=default)=>Exclusive(async()=>await SettingImpl(mode??await CurrentMode(token),name,token),token);
    /// <summary>Confirm primary-menu presence before requesting getsecondmenuitem options/value for explicit mode/name.</summary>
    /// <remarks>AbsentHDR would return-2222; it is neither a fixedOFF value nor an invitation to invent an option.</remarks>
    async Task<CameraSetting> SettingImpl(string mode,string name,CancellationToken token)
    {
        var menu=await Menu(mode,token);if(!menu.ContainsKey(name))throw new CameraStateException(name+" is not exposed in "+mode+" at the current resolution/HDR setting. Select an offered compatible resolution first.");
        var r=await Read("getsecondmenuitem",token,("-workmode",mode),("-name",name));
        return new(name,r.Required("value"),r.Required("item").Split(','),Writable.Contains(name)&&VerifiedModes.Contains(mode));
    }

    /// <summary>GET setcurworkmode.cgi?-workmode=MODE, then GET getcurworkmode to confirm.</summary>
    /// <remarks>Persistent user operation, permitted only while idle. A lost acknowledgement is reconciled by readback,
    /// never a second write. Native Wi-Fi and USB PC Camera are separate physical states; this cannot enable Wi-Fi.</remarks>
    public Task<string> SelectModeAsync(string mode,CancellationToken token=default)=>Exclusive(async()=>{await RequireIdle(token);return await SelectModeImpl(mode,token);},token);
    /// <summary>Skip an already-selected mode; otherwise send setcurworkmode once and verify getcurworkmode.</summary>
    /// <remarks>Missing acknowledgement is reconciled by a read, never a second mode mutation. Caller establishes idle.</remarks>
    async Task<string> SelectModeImpl(string mode,CancellationToken token)
    {
        Verified(mode);if(await CurrentMode(token)==mode)return mode;
        try{await Write("setcurworkmode",token,options.ReadTimeoutSeconds,("-workmode",mode));}
        catch(CameraException e) when(e is not CameraRejectedException){log?.Invoke("Mode acknowledgement uncertain; checking actual mode. "+e.Message);}
        string actual=await CurrentMode(token);if(actual!=mode)throw new CameraStateException($"Requested mode '{mode}', accepted '{actual}'. No automatic substitute or retry.");
        return actual;
    }

    /// <summary>GET setcurparameter.cgi with -workmode/-name/-value, then read the entire active menu.</summary>
    /// <remarks>Only acquisition-setting names on the explicit whitelist can be changed. No network/storage/system controls.
    /// Changes persist. No hidden bootstrap or fallback occurs whenHDR is absent: explicitly select an offered compatible
    /// Resolution first. Whole-menu readback reports automatic changes such as50MP→ShutterAuto andHDR→renamedResolution.
    /// Known SuperView readback aliases4K25S/1080P25S are compared with the corresponding advertised option labels.</remarks>
    public Task<SettingChange> SetSettingAsync(string name,string value,CancellationToken token=default)=>Exclusive<SettingChange>(async()=>
    {
        await RequireIdle(token);string mode=await CurrentMode(token);Verified(mode);
        if(!Writable.Contains(name))throw new CameraStateException("Write is not verified/allowed for setting: "+name);
        var before=await Menu(mode,token);var setting=await SettingImpl(mode,name,token);
        string? offered=setting.Options.FirstOrDefault(v=>Canonical(name,v)==Canonical(name,value));
        if(offered is null)throw new CameraStateException($"'{value}' is not offered for {mode}/{name}. Actual choices: {string.Join(", ",setting.Options)}");
        if(Canonical(name,setting.Current)!=Canonical(name,offered))
        {
            try{await Write("setcurparameter",token,options.ReadTimeoutSeconds,("-workmode",mode),("-name",name),("-value",offered));}
            catch(CameraException e) when(e is not CameraRejectedException){log?.Invoke("Setting acknowledgement uncertain; reading back without retry. "+e.Message);}
        }
        var after=await Menu(mode,token);string actual=after.GetValueOrDefault(name,"<not exposed>");
        var changed=new Dictionary<string,string>();
        foreach(var key in before.Keys.Union(after.Keys).Where(k=>k!=name))
            if(before.GetValueOrDefault(key)!=after.GetValueOrDefault(key))changed[key]=$"{before.GetValueOrDefault(key,"<absent>")} → {after.GetValueOrDefault(key,"<absent>")}";
        return new(name,value,actual,Canonical(name,value)==Canonical(name,actual),after,changed);
    },token);

    // Total/used are observed cameraMB strings; do not guess unfamiliar units or claim a calibrated byte capacity.
    /// <summary>Read getsdstate; requireSDOK and a finite positive free margin in the observedMB unit strings.</summary>
    /// <remarks>Not a reservation or an exposure-size estimate. Another controller can consume space after this check.
    /// Unknown units/state fail closed; no format or storage-setting command is available.</remarks>
    async Task StorageReady(CancellationToken token)
    {
        var sd=await Read("getsdstate",token);if(sd.Required("sdstate")!="SDOK")throw new CameraStateException("SD storage is not ready: "+sd.Required("sdstate"));
        double Mb(string text)=>double.TryParse(text.EndsWith(" MB",StringComparison.Ordinal)?text[..^3]:"",NumberStyles.Float,CultureInfo.InvariantCulture,out double n)&&double.IsFinite(n)&&n>=0?n:throw new CameraException("Unknown SD capacity units.");
        if(Mb(sd.Required("total"))-Mb(sd.Required("used"))<1)throw new CameraStateException("Camera reports less than1MB free; acquisition not sent.");
    }

    /// <summary>GET getfilecount and inclusive getfilelistinfoios pages,20 entries per page starting at1.</summary>
    /// <remarks>Physical41-entry verification established inclusive1–20,21–40,41–41 behaviour. Count is logical catalog
    /// entries, not all SD companions. Duplicate/missing entries or count changes are explicit failures, never silently truncated.
    /// Requires idle to avoid recording-growth races. No preview/LRV substitution or delete operation exists.</remarks>
    public Task<CameraMedia[]> MediaAsync(bool companions=false,CancellationToken token=default)=>Exclusive(async()=>
    {
        await RequireIdle(token);var files=await Catalog(null,token);
        if(!companions)return files;var result=files.ToDictionary(f=>f.Path,StringComparer.Ordinal);
        foreach(var f in files)foreach(var c in await CompanionsImpl(f,token))result[c.Path]=c;
        return result.Values.ToArray();
    },token);
    /// <summary>Fetch verified inclusive20-item pages; known marks an older snapshot for bounded newest-first completion reads.</summary>
    /// <remarks>Full lists verify count both before and after. Capture deltas stop at a known entry and still require
    /// two identical positive-size snapshots after idle. The100000 logical-entry cap bounds memory, not advertised SD support.</remarks>
    async Task<CameraMedia[]> Catalog(HashSet<string>? known,CancellationToken token)
    {
        int count=Count(await Read("getfilecount",token));var files=new Dictionary<string,CameraMedia>(StringComparer.Ordinal);
        for(int start=1;start<=count;start+=20)
        {
            int end=Math.Min(count,start+19);var page=await Read("getfilelistinfoios",token,("-start",start.ToString(CultureInfo.InvariantCulture)),("-end",end.ToString(CultureInfo.InvariantCulture)));
            if(page.Files.Length>end-start+1)throw new CameraException("Catalog page exceeds requested inclusive bounds.");
            foreach(var f in page.Files)if(!files.TryAdd(f.Path,f))throw new CameraException("Duplicate catalog path; refresh after camera becomes idle.");
            if(known is not null&&files.Keys.Any(known.Contains))break; // Verified newest-first order bounds capture completion reads.
        }
        if(known is null && (files.Count!=count || Count(await Read("getfilecount",token))!=count))throw new CameraException("Catalog count changed or pagination is incomplete; nothing is silently omitted.");
        return files.Values.ToArray();
    }
    static int Count(CgiReply r)=>int.TryParse(r.Required("count"),NumberStyles.None,CultureInfo.InvariantCulture,out int n)&&n<=100000?n:throw new CameraException("Catalog count outside0–100000 bound.");

    /// <summary>HEAD siblingRAWP*.DNG and MP4 .gcsv/.GCSV paths, using original path stems.</summary>
    /// <remarks>HiddenDNG was physically observed despite unchanged catalog count. GCSV has been physically preserved for
    /// Gyro Flow; availability through this path must be confirmed.404 alone means missing; failures propagate as unknown.
    /// Two matching positive lengths are required. THM/LRV are not silently substituted or downloaded as originals.</remarks>
    public Task<CameraMedia[]> CompanionsAsync(CameraMedia file,CancellationToken token=default)=>Exclusive(()=>CompanionsImpl(file,token),token);
    /// <summary>Probe same-stem DNG/gyro paths with HEAD and stable positive lengths; no catalog count inference.</summary>
    /// <remarks>Only404 is absence. Lower/upper GCSV case variants are tried without duplicating server/FAT aliases.
    /// Firmware may hide a DNG in the catalog; preserve the whole SD tree if HTTP cannot confirm that companion.</remarks>
    async Task<CameraMedia[]> CompanionsImpl(CameraMedia file,CancellationToken token)
    {
        HttpCameraTransport.MediaUrlPath(file.Path);if(file.Path.LastIndexOf('.')<=file.Path.LastIndexOf('/'))return [];string stem=file.Path[..file.Path.LastIndexOf('.')];var candidates=new List<string>();
        if(Path.GetFileName(file.Path).StartsWith("RAWP",StringComparison.OrdinalIgnoreCase)&&file.Path.EndsWith(".JPG",StringComparison.OrdinalIgnoreCase))candidates.Add(stem+".DNG");
        if(file.Path.EndsWith(".MP4",StringComparison.OrdinalIgnoreCase)){candidates.Add(stem+".gcsv");candidates.Add(stem+".GCSV");}
        var result=new List<CameraMedia>();var failures=new List<string>();
        foreach(string path in candidates)
        {
            if(path.EndsWith(".GCSV",StringComparison.Ordinal)&&result.Any(f=>f.Path.EndsWith(".gcsv",StringComparison.OrdinalIgnoreCase)))continue; // FAT/server case aliases must not create duplicate sidecars.
            try
            {
                long? length=await transport.HeadAsync(path,token);if(length is null)continue;
                await Task.Delay(200,token);if(await transport.HeadAsync(path,token)!=length)throw new CameraException("Companion length is not stable; wait and refresh: "+path);
                result.Add(new(path,length.Value,"",path.EndsWith(".DNG",StringComparison.OrdinalIgnoreCase)?"hidden DNG":"gyro sidecar"));
            }
            catch(IOException e) when(!token.IsCancellationRequested)
            {failures.Add(path+": "+e.Message);log?.Invoke("Companion alias could not be confirmed: "+failures[^1]);}
        }
        // A failing lowercase lookup must not suppress the existing uppercase
        // route. One stable alias confirms the gyro sidecar; errors with no
        // confirmed alias remain unknown even if a different alias returned404.
        if(result.Count==0&&failures.Count>0)throw new CameraException("Companion presence remains unknown. "+string.Join("; ",failures));
        if(candidates.Any(p=>p.EndsWith(".DNG",StringComparison.Ordinal))&&!result.Any(p=>p.Path.EndsWith(".DNG",StringComparison.OrdinalIgnoreCase)))
            log?.Invoke("Hidden DNG not confirmed for "+file.Path+". This is not replaced by the JPEG; preserve the complete SD contents if required.");
        return result.ToArray();
    }

    /// <summary>Preserve stable originals when companion verification fails after confirmed acquisition completion.</summary>
    /// <remarks>Nomad returned HTTP500 for video companion HEAD after idle/stable MP4 confirmation. Such a failure
    /// means companion presence is unknown, not that the recording is still running. Explicit companion queries stay
    /// strict. Cancellation still propagates; this helper does not clear an uncertain trigger or retry any mutation.</remarks>
    async Task<CameraMedia[]> CompletedCompanions(CameraMedia[] originals,List<string> warnings,CancellationToken token)
    {
        var all=originals.ToList();
        foreach(var file in originals)
        {
            try{all.AddRange(await CompanionsImpl(file,token));}
            catch(IOException e) when(!token.IsCancellationRequested)
            {warnings.Add("Original confirmed, but companion presence is unknown for "+file.Path+": "+e.Message+" Preserve the complete SD contents; no missing-file claim is made.");}
        }
        return all.ToArray();
    }

    /// <summary>Poll getcurallinfo/catalog until idle plus two identical new-file signatures with the expected original extension.</summary>
    /// <remarks>Outer exposure/completion deadline bounds the loop. Long shutter, ISP processing and SD flush can outlast
    /// nominal exposure. Read failures may recover; no trigger is sent here and absence is not automatically retried.</remarks>
    async Task<CameraMedia[]> WaitFiles(HashSet<string> before,string extension,CancellationToken token,bool allowEmptyTimelapse=false)
    {
        string previous="";var settle=Stopwatch.StartNew();int emptyReads=0;
        while(true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if((await State(token)).GetValueOrDefault("state")=="21")
                {
                    var files=(await Catalog(before,token)).Where(f=>!before.Contains(f.Path)).ToArray();
                    if(files.Length==0)emptyReads++;else emptyReads=0;
                    // A stopped native time-lapse can legitimately have no output before its first interval.
                    // This returns an explicit no-file warning, never a successful media-verification claim.
                    if(allowEmptyTimelapse&&files.Length==0&&emptyReads>=2&&settle.Elapsed.TotalSeconds>=2)return [];
                    string signature=string.Join('|',files.OrderBy(f=>f.Path).Select(f=>f.Path+":"+f.Size));
                    if(files.All(f=>f.Size>0)&&files.Any(f=>f.Path.EndsWith(extension,StringComparison.OrdinalIgnoreCase)))
                    {if(signature==previous)return files;previous=signature;}
                }
            }
            catch(IOException e) when(e is not CameraRejectedException&&!token.IsCancellationRequested){log?.Invoke("Completion read temporarily unavailable: "+e.Message);}
            await Task.Delay(300,token);
        }
    }

    /// <summary>GET photo.cgi?&amp;-type=photo once, in Normal Photo/Raw Photo/Long Exposure.</summary>
    /// <remarks>A temporary mode argument restores the initial mode only after confirmed idle/stable new originals.
    /// Long HTTP acknowledgement may take exposure+processing time. Lost replies are reconciled through state/catalog,
    /// never retriggered. Cancellation cannot physically abort an exposure; uncertain completion defers restoration.
    /// RAW adds a hiddenDNG, but its exposure can differ from JPEG (including requested30s). No matched exposure is promised.</remarks>
    public Task<AcquisitionResult> PhotoAsync(string? temporaryMode=null,CancellationToken token=default)=>Exclusive<AcquisitionResult>(async()=>
    {
        await RequireIdle(token);string initial=await CurrentMode(token),mode=temporaryMode??initial;
        if(mode is not ("Normal Photo" or "Raw Photo" or "Long Exposure"))throw new CameraStateException("Select a verified photographic mode or pass --mode explicitly.");
        bool sent=false,complete=false,restored=initial==mode;var warnings=new List<string>();CameraMedia[] files=[];Dictionary<string,string> settings=[];
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(options.CaptureTimeoutSeconds));
        try
        {
            await SelectModeImpl(mode,deadline.Token);await StorageReady(deadline.Token);settings=await Menu(mode,deadline.Token);
            var before=(await Catalog(null,deadline.Token)).Select(f=>f.Path).ToHashSet(StringComparer.Ordinal);
            sent=true;
            try{await Write("photo",deadline.Token,options.CaptureTimeoutSeconds,("-type","photo"));}
            catch(CameraRejectedException){sent=false;throw;}
            catch(CameraException e){warnings.Add("Trigger acknowledgement uncertain; reconciled without retry: "+e.Message);}
            files=await WaitFiles(before,".JPG",deadline.Token);complete=true;log?.Invoke("New primary originals confirmed: "+string.Join(", ",files.Select(f=>f.Path)));
            files=await CompletedCompanions(files,warnings,deadline.Token);
            if(mode=="Raw Photo"&&!files.Any(f=>f.Path.EndsWith(".DNG",StringComparison.OrdinalIgnoreCase)))warnings.Add("JPEG completed, but hiddenDNG is not confirmed. Preserve the complete SD contents and probe again later.");
        }
        catch(Exception e) when(sent && e is IOException or OperationCanceledException)
        {uncertain=true;throw new AmbiguousOperationException("Photo was sent and will NOT be retried. Completion/companions may be uncertain; reconcile camera/catalog before another capture. "+e.Message,e);}
        finally
        {
            if(initial!=mode && (!sent||complete))restored=await RestoreMode(initial);
            else if(initial!=mode)log?.Invoke("Initial mode restoration deferred because exposure completion is uncertain: "+initial);
        }
        if(!restored){uncertain=true;throw new AmbiguousOperationException("Photo files completed, but initial mode restoration failed. Set mode manually after reconciliation.");}
        return new(mode,warnings.Count==0?"verified stable catalog":"verified with warnings",files,settings,warnings.ToArray(),restored);
    },token);

    // Night Scene is NOT ordinary record.cgi: it was physically verified using photo/phototimelapse start/stop.
    // Timelapse Video uses record.cgi; Timelapse Photo uses the same photo/phototimelapse branch as Night Scene.
    /// <summary>Send the physically verified native start/stop route for the explicit recording mode.</summary>
    /// <remarks>Normal/Timelapse Video:record.cgi with-cmd=start/stop. Night Scene/Timelapse Photo:
    /// photo.cgi with-type=phototimelapse and-cmd=start/stop. Night's photo-named endpoint produces a video original.
    /// No other advertised modes are guessed. A missing reply is ambiguous and is not replayed.</remarks>
    async Task RecordingCommand(string mode,string command,CancellationToken token)
    {
        if(mode is "Night Scene" or "Timelapse Photo")await Write("photo",token,options.ReadTimeoutSeconds,("-type","phototimelapse"),("-cmd",command));
        else if(mode is "Normal Video" or "Timelapse Video")await Write("record",token,options.ReadTimeoutSeconds,("-cmd",command));
        else throw new CameraStateException("Recording command is not verified for "+mode);
    }
    /// <summary>Poll only getcurallinfo until the caller's expected20/21 code; caller supplies the finite deadline.</summary>
    async Task WaitState(string expected,CancellationToken token)
    {
        while(true){if((await State(token)).GetValueOrDefault("state")==expected)return;await Task.Delay(250,token);}
    }

    /// <summary>Start ordinary/time-lapse/Night recording in the currently selected verified recording mode.</summary>
    /// <remarks>Requires idle/storage. Ownership is armed BEFORE sending, to support bounded cleanup after a lost reply.
    /// Only state20 confirms running. No existing recording is stopped or adopted. CLI start deliberately leaves it running.</remarks>
    public Task<string> StartAsync(CancellationToken token=default)=>Exclusive(()=>StartImpl(token),token);
    /// <summary>Preflight idle/SD, snapshot originals/settings, arm local ownership, then use the mode-specific start route.</summary>
    /// <remarks>Acknowledgement can be lost after start; observed state20 confirms it without another trigger.
    /// Uncertain start retains ownership for bounded cleanup, while a clear CGI rejection releases it.</remarks>
    async Task<string> StartImpl(CancellationToken token)
    {
        await RequireIdle(token);await StorageReady(token);string mode=await CurrentMode(token);
        if(mode is not ("Normal Video" or "Timelapse Video" or "Timelapse Photo" or "Night Scene"))throw new CameraStateException("This mode is not a verified recording mode.");
        var before=(await Catalog(null,token)).Select(f=>f.Path).ToHashSet(StringComparer.Ordinal);var settings=await Menu(mode,token);
        owned=new(mode,before,settings);
        try
        {
            try{await RecordingCommand(mode,"start",token);}
            catch(CameraRejectedException){owned=null;throw;}
            catch(CameraException e){log?.Invoke("Start acknowledgement uncertain; checking state without retrigger: "+e.Message);}
            using var check=CancellationTokenSource.CreateLinkedTokenSource(token);check.CancelAfter(TimeSpan.FromSeconds(options.ReadTimeoutSeconds+5));
            await WaitState("20",check.Token);uncertain=false;return mode;
        }
        catch(Exception e) when(e is IOException or OperationCanceledException)
        {uncertain=true;throw new AmbiguousOperationException("Recording start was sent once. It may be running; ownership retained for explicit stop/shutdown cleanup.",e);}
    }

    /// <summary>Stop via the mode-specific endpoint, then confirm idle and stable files if this process started it.</summary>
    /// <param name="allowExternal">True only for an explicit user stop command. Automatic cleanup must pass false.</param>
    /// <param name="token">Cancellation stops waiting; an unconfirmed stop remains uncertain and is never retried automatically.</param>
    /// <remarks>Without ownership or explicit user intent, a pre-existing recording is never interrupted.</remarks>
    public Task<AcquisitionResult> StopAsync(bool allowExternal=false,CancellationToken token=default)=>Exclusive(()=>StopImpl(allowExternal,token),token);
    /// <summary>Send one mode-specific stop when needed, confirm idle21, then associate stable originals only with local ownership.</summary>
    /// <remarks>External stop requires explicit intent. Time-lapse stopped before its first interval can return a clear
    /// no-original-confirmed warning rather than a false media claim. Changed external mode prevents automatic cleanup.</remarks>
    async Task<AcquisitionResult> StopImpl(bool allowExternal,CancellationToken token)
    {
        var s=await State(token);string mode=s.GetValueOrDefault("mode","");
        if(owned is null&&!allowExternal)throw new CameraStateException("No owned recording; explicit user stop is required.");
        if(owned is not null&&owned.Mode!=mode&&!allowExternal)throw new CameraStateException("Camera mode changed outside this application; automatic stop refused.");
        var recording=owned;var warnings=new List<string>();
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(options.CaptureTimeoutSeconds));
        try
        {
            if(s.GetValueOrDefault("state")!="21")
            {
                try{await RecordingCommand(mode,"stop",deadline.Token);}
                catch(CameraException e) when(e is not CameraRejectedException){warnings.Add("Stop reply uncertain; checking idle without a second stop: "+e.Message);}
            }
            await WaitState("21",deadline.Token);owned=null;
            CameraMedia[] files=recording is null?[]:await WaitFiles(recording.Before,mode=="Timelapse Photo"?".JPG":".MP4",deadline.Token,allowEmptyTimelapse:mode is "Timelapse Photo" or "Timelapse Video");
            if(recording is not null&&files.Length==0)warnings.Add("Time-lapse stopped idle before any new original was confirmed. It may have stopped before the first interval; refresh the catalog later. No media completion is claimed.");
            var all=await CompletedCompanions(files,warnings,deadline.Token);
            if(recording?.Settings.GetValueOrDefault("Gyro EIS")=="Gyro Flow"&&!all.Any(f=>f.Path.EndsWith(".gcsv",StringComparison.OrdinalIgnoreCase)))
                warnings.Add("Gyro Flow original completed but GCSV not confirmed over HTTP; preserve the full SD directory.");
            uncertain=false;return new(mode,recording is null?"idle confirmed; prior filenames not associated":files.Length==0?"stopped idle; no new original confirmed":"stopped; stable new media",all.ToArray(),recording?.Settings??[],warnings.ToArray(),true);
        }
        catch(Exception e) when(e is IOException or OperationCanceledException)
        {uncertain=true;throw new AmbiguousOperationException("Stop/completion is not fully confirmed. Do not assume recording ended or duplicate a capture. "+e.Message,e);}
    }

    /// <summary>Start, wait a finite wall duration, stop and verify originals. Optional mode selection is temporary.</summary>
    /// <remarks>Normal Video/Timelapse Video/Night/Timelapse Photo share this orchestration, not trigger endpoints.
    /// Cancellation attempts bounded owned-stop cleanup independently of the cancelled caller token. Original settings
    /// are not silently replaced; only a temporary mode selection is restored when idle is confirmed.</remarks>
    public Task<AcquisitionResult> TimedAsync(double seconds,string? temporaryMode=null,CancellationToken token=default)=>Exclusive(async()=>
    {
        if(!double.IsFinite(seconds)||seconds<=0||seconds>86400)throw new ArgumentException("Duration must be>0 and<=86400seconds.");
        await RequireIdle(token);string initial=await CurrentMode(token);bool switched=temporaryMode is not null&&temporaryMode!=initial;bool restored=!switched;
        AcquisitionResult? result=null;
        try
        {
            if(temporaryMode is not null)await SelectModeImpl(temporaryMode,token);
            await StartImpl(token);await Task.Delay(TimeSpan.FromSeconds(seconds),token);result=await StopImpl(false,token);
        }
        finally
        {
            if(owned is not null)
            {
                using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(25));
                try{await StopImpl(false,cleanup.Token);}catch(Exception e){log?.Invoke("Owned recording cleanup NOT confirmed: "+e.Message);}
            }
            if(switched&&owned is null)restored=await RestoreMode(initial);
        }
        if(!restored){uncertain=true;throw new AmbiguousOperationException("Recording completed, but temporary mode restoration is incomplete.");}
        return result! with{InitialModeRestored=restored};
    },token);
    /// <summary>Restore only a temporary mode, using a fresh20-second cleanup deadline and confirmed idle/readback.</summary>
    /// <remarks>Persistent user settings are never rolled back here. A prior ambiguous acquisition blocks restoration;
    /// false is reported as incomplete cleanup, not successful capture acceptance.</remarks>
    async Task<bool> RestoreMode(string mode)
    {
        using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        try{await RequireIdle(cleanup.Token);await SelectModeImpl(mode,cleanup.Token);return true;}
        catch(Exception e){log?.Invoke("Mode restoration not confirmed: "+e.Message);return false;}
    }

    /// <summary>GET /sd/... into a uniquely named partial; validate HEAD/expected length and atomically install without overwrite.</summary>
    /// <remarks>Requires idle. Collisions fail or receive a numbered filename only when renameCollisions=true.
    /// Cancellation/incomplete transfer leaves the partial explicitly named. Camera originals and companions are never modified.
    /// The local SHA256 can verify later copies but is not an independent remote-file checksum.</remarks>
    public Task<DownloadResult> DownloadAsync(CameraMedia file,string directory,bool renameCollisions=false,IProgress<TransferProgress>? progress=null,CancellationToken token=default)=>Exclusive<DownloadResult>(async()=>
    {
        await RequireIdle(token);HttpCameraTransport.MediaUrlPath(file.Path);
        long? length=await transport.HeadAsync(file.Path,token);
        if(length is null||file.Size>0&&length!=file.Size)throw new CameraException("Original HEAD is absent or differs from listed size; refresh catalog before downloading.");
        string name=Path.GetFileName(file.Path);
        if(name.EndsWith(' ')||name.EndsWith('.')||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.Split('.')[0].ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL"||Enumerable.Range(1,9).Any(n=>name.Split('.')[0].Equals("COM"+n,StringComparison.OrdinalIgnoreCase)||name.Split('.')[0].Equals("LPT"+n,StringComparison.OrdinalIgnoreCase)))
            throw new CameraException("Camera filename is not a safe local Windows filename.");
        directory=Path.GetFullPath(directory);Directory.CreateDirectory(directory);string destination=ChooseName(directory,name,renameCollisions);
        string partial=destination+".partial-"+Guid.NewGuid().ToString("N");
        try
        {
            string digest=await transport.DownloadAsync(file.Path,partial,length.Value,progress,token);
            if(new FileInfo(partial).Length!=length.Value)throw new CameraException("Local original size mismatch; partial retained.");
            for(int attempt=0;;attempt++)
            {
                try{File.Move(partial,destination,false);break;}
                catch(IOException) when(renameCollisions&&attempt<999&&File.Exists(destination)){destination=ChooseName(directory,name,true);}
            }
            return new(file.Path,destination,length.Value,digest);
        }
        catch(Exception e) when(e is IOException or OperationCanceledException)
        {throw new CameraException("Download not completed. Existing files untouched; any partial is at "+partial+". "+e.Message,e);}
    },token);
    static string ChooseName(string directory,string name,bool rename)
    {
        string path=Path.Combine(directory,name);if(!File.Exists(path)&&!Directory.Exists(path))return path;
        if(!rename)throw new IOException("Local filename already exists: "+name);
        for(int i=1;i<=10000;i++){path=Path.Combine(directory,Path.GetFileNameWithoutExtension(name)+$" ({i})"+Path.GetExtension(name));if(!File.Exists(path)&&!Directory.Exists(path))return path;}
        throw new IOException("No free numbered local filename.");
    }
}
