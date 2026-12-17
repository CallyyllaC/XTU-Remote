using XtuRemote.Core;

namespace XtuRemote.Desktop;

/// <summary>Single-window prototype UI. Camera communication lives in XtuRemote.Core, not event handlers.</summary>
public sealed class MainForm : Form
{
    readonly TextBox address=new(){Text="192.168.1.1",Width=125,AccessibleName="Camera IPv4 address"};
    readonly TextBox decoder=new(){Width=290,AccessibleName="FFmpeg executable path"};
    readonly Label status=new(){AutoSize=false,Dock=DockStyle.Fill,Text="Disconnected. Join camera Wi-Fi using Windows first.",AutoEllipsis=true};
    readonly Label previewMessage=new(){Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,BackColor=Color.FromArgb(30,35,39),ForeColor=Color.White,Text="Preview stopped"};
    readonly PictureBox picture=new(){Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,BackColor=Color.FromArgb(30,35,39),AccessibleName="Actual camera preview, not native originals"};
    readonly TextBox log=new(){Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,AccessibleName="Camera diagnostic log"};
    readonly ComboBox modes=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=190,AccessibleName="Verified native mode"};
    readonly ComboBox values=new(){DropDownStyle=ComboBoxStyle.DropDownList,Width=240,AccessibleName="Currently offered setting values"};
    readonly ListView settings=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,AccessibleName="Actual current camera settings"};
    readonly ListView media=new(){Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=true,HideSelection=false,AccessibleName="Native originals and confirmed companions"};
    readonly Label settingNote=new(){AutoSize=false,Dock=DockStyle.Fill,Text="Select a setting to retrieve current options.",AutoEllipsis=true};
    readonly Label modeNote=new(){AutoSize=false,Dock=DockStyle.Fill,Text="Mode changes and direct setting changes persist.",AutoEllipsis=true};
    readonly Panel cameraPanel=new(){Dock=DockStyle.Fill};
    readonly Button apply=new(){Text="&Apply value",AutoSize=true};
    readonly Button cancel=new(){Text="&Cancel waiting / transfer",AutoSize=true,Enabled=false};
    readonly PreviewPlayer preview=new();
    readonly Func<CameraOptions,Action<string>,CameraClient> cameraFactory;
    readonly SemaphoreSlim uiGate=new(1,1);
    readonly System.Windows.Forms.Timer screenTimer=new(){Interval=200};
    readonly System.Windows.Forms.Timer statusTimer=new(){Interval=3000};
    CancellationTokenSource? jobCancellation;
    CameraClient? camera;
    CameraStatus? latest;
    string currentAddress="",identity="",selectedSetting="";
    bool refreshing,connected,closing,previewWanted,previewAutoBlocked;
    byte[]? pendingFrame;
    DateTimeOffset lastSeen;
    string pauseReason="Preview stopped";
    Button? photoAction,startAction,stopAction;

    /// <summary>Build native controls with asynchronous jobs; no connection, acquisition or network changes on construction.</summary>
    public MainForm():this((options,log)=>new CameraClient(options,log:log)){}
    internal MainForm(Func<CameraOptions,Action<string>,CameraClient> cameraFactory)
    {
        this.cameraFactory=cameraFactory;
        Text="XTU Remote — because apparently the camera didn't need a phone after all";Width=1300;Height=900;MinimumSize=new(1000,680);
        settings.Columns.Add("Setting",170);settings.Columns.Add("Actual value",205);
        media.Columns.Add("Original / companion",190);media.Columns.Add("Bytes",95);media.Columns.Add("Role",125);
        decoder.Text=FindFfmpeg();
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=3,ColumnCount=1,Padding=new(8)};
        root.RowStyles.Add(new(SizeType.Absolute,88));root.RowStyles.Add(new(SizeType.Percent,100));root.RowStyles.Add(new(SizeType.Absolute,122));Controls.Add(root);
        var top=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=2,ColumnCount=1};top.RowStyles.Add(new(SizeType.Absolute,37));top.RowStyles.Add(new(SizeType.Percent,100));root.Controls.Add(top,0,0);
        var connectRow=Flow();connectRow.Controls.Add(new Label{Text="Camera IPv4:",AutoSize=true,Margin=new(3,9,3,3)});connectRow.Controls.Add(address);
        connectRow.Controls.Add(Button("&Connect",()=>Job(Connect,false)));
        connectRow.Controls.Add(Button("&Disconnect",()=>Job(Disconnect,false)));
        connectRow.Controls.Add(Button("&Refresh status",()=>Job(RefreshStatus,false)));
        connectRow.Controls.Add(Button("Reconcile uncertain state",()=>Job(async t=>{EnsureCamera();latest=await camera!.ReconcileAsync(t);previewAutoBlocked=false;await RefreshSettings(t);UpdateStatus();},true)));
        cancel.Click+=(_,_)=>jobCancellation?.Cancel();connectRow.Controls.Add(cancel);top.Controls.Add(connectRow,0,0);top.Controls.Add(status,0,1);
        var split=new SplitContainer{Size=new(1200,600),Dock=DockStyle.Fill,Panel1MinSize=400,Panel2MinSize=350,SplitterDistance=700};root.Controls.Add(split,0,1);
        var previewLayout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2};previewLayout.RowStyles.Add(new(SizeType.Percent,100));previewLayout.RowStyles.Add(new(SizeType.Absolute,82));split.Panel1.Controls.Add(previewLayout);
        var imagePanel=new Panel{Dock=DockStyle.Fill};imagePanel.Controls.Add(picture);imagePanel.Controls.Add(previewMessage);previewLayout.Controls.Add(imagePanel,0,0);
        var playback=Flow();playback.Controls.Add(new Label{Text="FFmpeg:",AutoSize=true,Margin=new(3,9,3,3)});playback.Controls.Add(decoder);
        playback.Controls.Add(Button("Browse…",BrowseDecoder));playback.Controls.Add(Button("Start preview",StartPreview));playback.Controls.Add(Button("Stop preview",async()=>{previewWanted=false;await PausePreview("Preview stopped");}));previewLayout.Controls.Add(playback,0,1);
        split.Panel2.Controls.Add(cameraPanel);var tabs=new TabControl{Dock=DockStyle.Fill};cameraPanel.Controls.Add(tabs);
        var settingsPage=new TabPage("Mode / settings");var mediaPage=new TabPage("Original media");tabs.TabPages.AddRange([settingsPage,mediaPage]);
        var settingsLayout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=6};
        foreach(float h in new[]{38f,47f,0f,40f,65f,80f})settingsLayout.RowStyles.Add(h==0?new(SizeType.Percent,100):new(SizeType.Absolute,h));settingsPage.Controls.Add(settingsLayout);
        var modeRow=Flow();modeRow.Controls.Add(modes);modeRow.Controls.Add(Button("Select mode",()=>Job(async t=>{EnsureCamera();await camera!.SelectModeAsync(modes.Text,t);await RefreshStatus(t);await RefreshSettings(t);},true)));settingsLayout.Controls.Add(modeRow,0,0);settingsLayout.Controls.Add(modeNote,0,1);
        settingsLayout.Controls.Add(settings,0,2);var valueRow=Flow();valueRow.Controls.Add(values);valueRow.Controls.Add(apply);settingsLayout.Controls.Add(valueRow,0,3);settingsLayout.Controls.Add(settingNote,0,4);
        var actions=Flow();actions.Controls.Add(photoAction=Button("Take photograph",()=>Job(async t=>{EnsureCamera();ShowAcquisition(await camera!.PhotoAsync(token:t));},true)));
        actions.Controls.Add(startAction=Button("Start native recording",()=>Job(async t=>{EnsureCamera();Log("Started native mode: "+await camera!.StartAsync(t));},true)));
        actions.Controls.Add(stopAction=Button("Stop native acquisition",()=>Job(StopRecording,true)));settingsLayout.Controls.Add(actions,0,5);
        settings.SelectedIndexChanged+=async(_,_)=>
        {
            if(refreshing||settings.SelectedItems.Count==0||closing)return;
            string name=settings.SelectedItems[0].Text;
            await Job(async t=>{EnsureCamera();selectedSetting=name;var setting=await camera!.SettingAsync(name,token:t);values.Items.Clear();values.Items.AddRange(setting.Options);values.SelectedIndex=Array.IndexOf(setting.Options,setting.Current);apply.Enabled=setting.WriteVerified;settingNote.Text=setting.WriteVerified?"Readback is authoritative; dependent options refresh after Apply.":"Write is not verified for this reported setting.";},false);
        };
        apply.Click+=async(_,_)=>await Job(async t=>
        {
            EnsureCamera();if(selectedSetting.Length==0||values.SelectedItem is null)throw new CameraStateException("Select an offered setting/value first.");
            var result=await camera!.SetSettingAsync(selectedSetting,values.Text,t);
            Log($"Requested {result.Name}={result.Requested}; actual={result.Accepted}; matched={result.Matched}.");
            foreach(var change in result.AutomaticChanges)Log("Automatic change: "+change.Key+" "+change.Value);
            await RefreshSettings(t);if(!result.Matched)throw new CameraStateException("Camera acknowledged but did not accept the requested value. No substitute was applied by the application.");
        },true);
        var mediaLayout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3};mediaLayout.RowStyles.Add(new(SizeType.Absolute,80));mediaLayout.RowStyles.Add(new(SizeType.Percent,100));mediaLayout.RowStyles.Add(new(SizeType.Absolute,70));mediaPage.Controls.Add(mediaLayout);
        mediaLayout.Controls.Add(new Label{Text="Catalog omits some companions. Discover/download probes selected RAW DNG and gyro sidecars. Originals are never replaced by LRV/preview files.",Dock=DockStyle.Fill},0,0);mediaLayout.Controls.Add(media,0,1);
        var mediaActions=Flow();mediaActions.Controls.Add(Button("Refresh originals",()=>Job(RefreshMedia,false)));mediaActions.Controls.Add(Button("Find companions",()=>Job(FindCompanions,false)));mediaActions.Controls.Add(Button("Download selected…",()=>Job(DownloadSelected,false)));mediaLayout.Controls.Add(mediaActions,0,2);
        root.Controls.Add(log,0,2);cameraPanel.Enabled=false;
        preview.Frame+=bytes=>Interlocked.Exchange(ref pendingFrame,bytes);
        preview.StateChanged+=text=>Log("Preview: "+text);
        screenTimer.Tick+=(_,_)=>RenderPreview();screenTimer.Start();statusTimer.Tick+=async(_,_)=>await PollStatus();statusTimer.Start();
        FormClosing+=OnClosing;
    }
    static FlowLayoutPanel Flow()=>new(){Dock=DockStyle.Fill,WrapContents=true,AutoScroll=true};
    static Button Button(string text,Func<Task> action)
    {var button=new Button{Text=text,AutoSize=true,Height=30};button.Click+=async(_,_)=>{try{await action();}catch(Exception e){MessageBox.Show(e.Message,"XTU Remote",MessageBoxButtons.OK,MessageBoxIcon.Warning);}};return button;}
    void Log(string text)
    {
        if(IsDisposed||closing)return;
        if(InvokeRequired){try{BeginInvoke(()=>Log(text));}catch(InvalidOperationException){}return;}
        if(log.TextLength>26000)log.Text=log.Text[^14000..];log.AppendText(DateTime.Now.ToString("HH:mm:ss")+" "+text+Environment.NewLine);
    }
    void EnsureCamera(){if(camera is null||!connected)throw new CameraStateException("Connect to the camera first.");}
    async Task Job(Func<CancellationToken,Task> action,bool pause)
    {
        if(closing)return;
        if(jobCancellation is not null){Log("Another UI operation is in progress; use Cancel or wait.");return;}
        using var cancellation=new CancellationTokenSource();jobCancellation=cancellation;cancel.Enabled=true;
        bool entered=false;cameraPanel.Enabled=false;
        try
        {
            status.Text="Working… cancellation stops waiting, not a physical exposure.";
            await uiGate.WaitAsync(cancellation.Token);entered=true;
            if(pause)await PausePreview("Preview paused for native operation");
            await action(cancellation.Token);
            if(camera is not null&&connected)await RefreshStatus(cancellation.Token);
        }
        catch(Exception e)
        {
            Log((cancellation.IsCancellationRequested?"Cancelled: ":"Operation failed: ")+e.Message);
            status.Text=e.Message;status.ForeColor=Color.DarkRed;
            if(e is AmbiguousOperationException){previewAutoBlocked=true;Log("Use Reconcile uncertain state before another capture; the trigger was not repeated.");}
        }
        finally
        {
            jobCancellation=null;cancel.Enabled=false;cameraPanel.Enabled=connected&&!closing;
            if(entered)uiGate.Release();
            if(!closing&&previewWanted&&!previewAutoBlocked&&camera is not null&&!camera.OwnsRecording&&!camera.NeedsReconciliation&&connected)
                try{await StartPreviewProcess();}catch(Exception e){Log(e.Message);}
        }
    }
    async Task Connect(CancellationToken t)
    {
        string requested=address.Text.Trim();
        if(camera is not null&&currentAddress!=requested&&(camera.OwnsRecording||camera.NeedsReconciliation))throw new CameraStateException("Resolve the current camera's owned/uncertain acquisition before changing address.");
        if(camera is null||currentAddress!=requested){camera=cameraFactory(new(requested),Log);currentAddress=requested;}
        var device=await camera.IdentityAsync(t);identity=device.GetValueOrDefault("name","camera")+" / firmware "+device.GetValueOrDefault("softversion","unknown");
        if(device.GetValueOrDefault("softversion")!="20.8.6.1.20261119.G")Log("Firmware differs from the protocol-verification unit; compatibility is unverified.");
        var reported=await camera.ModesAsync(t);modes.Items.Clear();modes.Items.AddRange(reported.Where(m=>m.OperationVerified).Select(m=>(object)m.Name).ToArray());
        Log($"Reported {reported.Length} modes; {reported.Count(m=>m.OperationVerified)} have verified operation mappings. Others are read-only through CLI.");
        connected=true;await RefreshStatus(t);await RefreshSettings(t);previewWanted=true;
    }
    async Task Disconnect(CancellationToken t)
    {
        previewWanted=false;await PausePreview("Disconnected");
        if(camera?.OwnsRecording==true)ShowAcquisition(await camera.StopAsync(false,t));
        if(camera?.NeedsReconciliation==true)throw new CameraStateException("Disconnect did not discard uncertainty. Reconcile or inspect the camera before closing.");
        connected=false;camera=null;latest=null;identity="";settings.Items.Clear();media.Items.Clear();status.Text="Disconnected. No host Wi-Fi settings were changed.";
    }
    async Task RefreshStatus(CancellationToken t)
    {if(camera is null)return;latest=await camera.StatusAsync(t);lastSeen=DateTimeOffset.UtcNow;connected=true;UpdateStatus();}
    void UpdateStatus()
    {
        if(latest is null)return;
        bool idle=latest.IsIdle&&camera?.NeedsReconciliation!=true;
        if(photoAction is not null)photoAction.Enabled=idle&&latest.Mode is "Normal Photo" or "Raw Photo" or "Long Exposure";
        if(startAction is not null)startAction.Enabled=idle&&latest.Mode is "Normal Video" or "Timelapse Video" or "Timelapse Photo" or "Night Scene";
        if(stopAction is not null)stopAction.Enabled=(camera?.OwnsRecording==true||latest.State=="20")&&latest.Mode is "Normal Video" or "Timelapse Video" or "Timelapse Photo" or "Night Scene";
        status.ForeColor=camera?.NeedsReconciliation==true?Color.DarkRed:SystemColors.ControlText;
        status.Text=$"{identity} | {latest.Mode} / state {latest.State}, elapsed {latest.Elapsed}s | Battery {latest.Battery.GetValueOrDefault("capacity","?")}% AC {latest.Battery.GetValueOrDefault("ac","?")} charge {latest.Battery.GetValueOrDefault("charge","?")} | SD {latest.Storage.GetValueOrDefault("sdstate","?")} {latest.Storage.GetValueOrDefault("used","?")} / {latest.Storage.GetValueOrDefault("total","?")}"+(camera?.NeedsReconciliation==true?" | UNCERTAIN — reconcile before another capture":"");
    }
    async Task RefreshSettings(CancellationToken t)
    {
        EnsureCamera();var actual=await camera!.SettingsAsync(token:t);refreshing=true;
        try
        {
            settings.Items.Clear();foreach(var p in actual)settings.Items.Add(new ListViewItem([p.Key,p.Value]));
            selectedSetting="";values.Items.Clear();apply.Enabled=false;
            if(latest is not null){modes.SelectedItem=latest.Mode;modeNote.Text="Actual mode: "+latest.Mode+". Select mode/Apply persist; acquisition does not silently change settings.";}
        }
        finally{refreshing=false;}
    }
    async Task StopRecording(CancellationToken t)
    {
        EnsureCamera();bool external=!camera!.OwnsRecording;
        if(external&&MessageBox.Show(this,"Explicitly stop the camera's current recording? This application did not start it.","Stop external acquisition",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
        ShowAcquisition(await camera.StopAsync(external,t));previewAutoBlocked=false;
    }
    void ShowAcquisition(AcquisitionResult result)
    {Log(result.Outcome+" / "+result.Mode);foreach(var f in result.Files)Log($"{f.Path} ({f.Size} bytes, {f.Role})");foreach(var w in result.Warnings)Log("Warning: "+w);}
    void AddMedia(CameraMedia f)
    {
        if(media.Items.Cast<ListViewItem>().Any(i=>(i.Tag as CameraMedia)?.Path==f.Path))return;
        media.Items.Add(new ListViewItem([Path.GetFileName(f.Path),f.Size.ToString(),f.Role]){Tag=f,ToolTipText=f.Path});
    }
    CameraMedia[] SelectedMedia()=>media.SelectedItems.Cast<ListViewItem>().Select(i=>(CameraMedia)i.Tag!).ToArray();
    async Task RefreshMedia(CancellationToken t){EnsureCamera();var rows=await camera!.MediaAsync(false,t);media.Items.Clear();foreach(var f in rows)AddMedia(f);Log($"Listed {rows.Length} native catalog entries; hidden companions are separate.");}
    async Task FindCompanions(CancellationToken t){EnsureCamera();var chosen=SelectedMedia();if(chosen.Length==0)throw new CameraStateException("Select an original first.");foreach(var f in chosen)foreach(var c in await camera!.CompanionsAsync(f,t))AddMedia(c);}
    async Task DownloadSelected(CancellationToken t)
    {
        EnsureCamera();var chosen=SelectedMedia();if(chosen.Length==0)throw new CameraStateException("Select one or more originals first.");
        using var folder=new FolderBrowserDialog{Description="Save original files and available DNG/gyro companions. Collisions receive numbered filenames.",UseDescriptionForTitle=true};
        if(folder.ShowDialog(this)!=DialogResult.OK)return;
        var savedPaths=new HashSet<string>(StringComparer.Ordinal);var failures=new List<string>();
        async Task Save(CameraMedia f)
        {
            if(savedPaths.Contains(f.Path))return;
            var progress=new Progress<TransferProgress>(p=>{if(!closing)status.Text=$"Downloading {Path.GetFileName(f.Path)}: {p.Bytes}/{p.TotalBytes} bytes";});
            var saved=await camera!.DownloadAsync(f,folder.SelectedPath,true,progress,t);Log("Original saved: "+saved.LocalPath+" SHA256 "+saved.Sha256);
            savedPaths.Add(f.Path);
        }
        // Save selected originals before optional companion probes. Preserve failures explicitly and keep
        // processing independent selections; cancellation still exits without pretending a transfer completed.
        foreach(var f in chosen)
        {
            try{await Save(f);}catch(IOException e) when(!t.IsCancellationRequested){failures.Add(f.Path+": "+e.Message);continue;}
            CameraMedia[] available;
            try{available=await camera!.CompanionsAsync(f,t);}
            catch(IOException e) when(!t.IsCancellationRequested)
            {Log("Warning: Optional companion lookup incomplete for "+f.Path+"; original saved and verified. Companion presence remains unknown. "+e.Message);continue;}
            try{foreach(var c in available)await Save(c);}
            catch(IOException e) when(!t.IsCancellationRequested){failures.Add("Companion transfer incomplete for "+f.Path+": "+e.Message);}
        }
        if(failures.Count>0)throw new CameraException("Some transfers/companions remain incomplete; completed originals are retained. "+string.Join("; ",failures));
    }
    async Task PollStatus()
    {
        if(closing||camera is null||jobCancellation is not null||!await uiGate.WaitAsync(0))return;
        try{using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));string? prior=latest?.Mode;await RefreshStatus(timeout.Token);if(prior!=latest?.Mode&&latest?.IsIdle==true)await RefreshSettings(timeout.Token);cameraPanel.Enabled=true;}
        catch(Exception e){connected=false;cameraPanel.Enabled=false;status.Text="Camera unavailable; last confirmed status "+(DateTimeOffset.UtcNow-lastSeen).TotalSeconds.ToString("F0")+"s ago. "+e.Message;status.ForeColor=Color.DarkRed;}
        finally{uiGate.Release();}
    }
    async Task BrowseDecoder()
    {using var dialog=new OpenFileDialog{Title="Select your FFmpeg executable",Filter="FFmpeg executable|ffmpeg.exe|Executable files|*.exe"};if(dialog.ShowDialog(this)==DialogResult.OK)decoder.Text=dialog.FileName;await Task.CompletedTask;}
    async Task StartPreview()
    {
        if(camera is null)throw new CameraStateException("Connect first.");previewWanted=true;previewAutoBlocked=false;
        if(camera.OwnsRecording||camera.IsBusy||camera.NeedsReconciliation)Log("Preview/native-operation coexistence remains unverified; this manual preview start is an explicit trial.");
        await StartPreviewProcess();
    }
    async Task StartPreviewProcess()
    {
        if(closing||camera is null||preview.IsRunning)return;pauseReason="";
        try{await preview.StartAsync(decoder.Text.Trim(),camera.PreviewUrl);}
        catch(Exception e){pauseReason="Preview unavailable — "+e.Message;throw;}
    }
    async Task PausePreview(string text){await preview.StopAsync();pauseReason=text;Interlocked.Exchange(ref pendingFrame,null);var old=picture.Image;picture.Image=null;old?.Dispose();previewMessage.Text=text;previewMessage.Visible=true;}
    void RenderPreview()
    {
        byte[]? frame=Interlocked.Exchange(ref pendingFrame,null);
        if(frame is not null&&preview.IsLive)
        {
            try{using var stream=new MemoryStream(frame,false);using var decoded=Image.FromStream(stream);var next=new Bitmap(decoded);var old=picture.Image;picture.Image=next;old?.Dispose();}
            catch(ArgumentException e){Log("Invalid preview frame: "+e.Message);}catch(OutOfMemoryException){Log("Preview image rejected; image dimensions/format invalid.");}
        }
        bool live=preview.IsLive;previewMessage.Visible=!live;
        if(!live)
        {
            previewMessage.Text=preview.IsRunning?"Preview stalled / connecting — no fresh frames\n"+preview.State:pauseReason.Length>0?pauseReason:preview.State;
            var old=picture.Image;picture.Image=null;old?.Dispose();
        }
    }
    async void OnClosing(object? sender,FormClosingEventArgs e)
    {
        if(closing)return;e.Cancel=true;closing=true;previewWanted=false;statusTimer.Stop();screenTimer.Stop();jobCancellation?.Cancel();status.Text="Closing: releasing preview and stopping only this application's recording…";
        await preview.DisposeAsync();
        using var cleanup=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        bool acquired=false;
        try
        {
            await uiGate.WaitAsync(cleanup.Token);acquired=true;
            if(camera?.OwnsRecording==true)await camera.StopAsync(false,cleanup.Token);
            if(camera?.NeedsReconciliation==true)MessageBox.Show(this,"An acquisition outcome remains uncertain. Check the camera/SD card before triggering again. A physical exposure cannot be cancelled by closing this window.","Camera outcome uncertain",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        catch(Exception error){MessageBox.Show(this,"Camera cleanup could not be confirmed: "+error.Message+" Check the camera; it may still be recording.","Shutdown warning",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        finally{if(acquired)uiGate.Release();var old=picture.Image;picture.Image=null;old?.Dispose();BeginInvoke(Close);}
    }
    /// <summary>Find operator-installed FFmpeg beside the app or on PATH; never download or install it automatically.</summary>
    public static string FindFfmpeg()
    {
        foreach(string dir in new[]{AppContext.BaseDirectory}.Concat((Environment.GetEnvironmentVariable("PATH")??"").Split(Path.PathSeparator)))
        {try{string file=Path.Combine(dir,"ffmpeg.exe");if(File.Exists(file))return file;}catch(ArgumentException){}}
        return "";
    }
}
