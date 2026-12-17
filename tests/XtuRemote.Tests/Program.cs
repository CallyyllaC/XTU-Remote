using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using XtuRemote.Core;
using XtuRemote.Cli;
using XtuRemote.Desktop;

internal static class Program
{
    static int assertions;static readonly List<object> results=[];
    static void Check(bool ok,string message){assertions++;if(!ok)throw new Exception(message);}
    static async Task Throws<T>(Func<Task> action,string message) where T:Exception
    {try{await action();}catch(T){assertions++;return;}throw new Exception(message);}
    static CameraClient Client(FakeCamera f,int capture=2)=>new(new(CaptureTimeoutSeconds:capture),f);
    [STAThread]
    static int Main(string[] args)
    {
        if(args.Contains("--preview-helper"))
        {
            if(args.Contains("--empty"))return 0;
            using var image=new Bitmap(64,36);using(var graphics=Graphics.FromImage(image)){graphics.Clear(Color.Teal);graphics.DrawString("TEST",SystemFonts.DefaultFont,Brushes.White,0,0);}
            using var stream=new MemoryStream();image.Save(stream,System.Drawing.Imaging.ImageFormat.Bmp);
            var stdout=Console.OpenStandardOutput();stdout.Write(stream.ToArray());stdout.Flush();if(args.Contains("--stall"))Thread.Sleep(20000);return 0;
        }
        async Task Test(string name,Func<Task> test)
        {
            var clock=Stopwatch.StartNew();try{await test();results.Add(new{name,status="passed",seconds=clock.Elapsed.TotalSeconds});Console.WriteLine("PASS "+name);}
            catch(Exception e){results.Add(new{name,status="FAILED",error=e.ToString()});Console.Error.WriteLine("FAIL "+name+": "+e.Message);}
        }
        async Task Tests()
        {
            await Test("CGI shapes, rejected values and menu alignment",async()=>
            {
                Check(CgiReply.Parse("Success").Acknowledged,"Success acknowledgement");
                Check(CgiReply.Parse("var x=\"a\\\"b\";").Required("x")=="a\"b","escaped strings");
                await Throws<CameraRejectedException>(()=>Task.Run(()=>CgiReply.Parse("var SvrFuncResult=\"-2222\";")),"CGI rejection");
                await Throws<CameraRejectedException>(()=>Task.Run(()=>CgiReply.Parse("SvrFuncResult=\"-2222\"\n")),"bare camera rejection without var/semicolon");
                await Throws<CameraException>(()=>Task.Run(()=>CgiReply.Parse("var item=\"a,b\";var cur=\"1\";").Menu()),"misaligned menu");
                await Throws<CameraException>(()=>Task.Run(()=>CgiReply.Parse("var x=\"1\";var x=\"2\";")),"duplicate conflict");
                await Throws<CameraException>(()=>Task.Run(()=>CgiReply.Parse("[{bad]")),"bad catalog JSON");
                await Throws<CameraException>(()=>Task.Run(()=>HttpCameraTransport.MediaUrlPath("sd/../secret.JPG")),"unsafe media path");
                Check(!CgiReply.Parse("").Acknowledged,"empty body is not mutation success");
            });
            await Test("Safe read retry, identity and complete status",async()=>
            {var f=new FakeCamera{ReadFailures=1};var c=Client(f);Check((await c.IdentityAsync())["name"].StartsWith("Synthetic"),"identity");Check(f.Requests.Count(x=>x.Endpoint=="getdeviceattr")==2,"one read retry");Check((await c.StatusAsync()).Storage["sdstate"]=="SDOK","status");Check((await c.ModesAsync()).Any(m=>!m.OperationVerified),"reported versus verified");});
            await Test("Dynamic HDR/resolution/50MP dependencies and whole-menu readback",async()=>
            {
                var f=new FakeCamera();var c=Client(f);var changed=await c.SetSettingAsync("Resolution","50MP HDR(4:3)");Check(changed.Matched&&changed.AutomaticChanges.ContainsKey("Shutter"),"50MP reset reported");
                Check((await c.SettingAsync("Shutter")).Options.SequenceEqual(new[]{"Auto"}),"50MP dynamic Auto-only");
                await Throws<CameraStateException>(()=>c.SetSettingAsync("Shutter","10Sec"),"unoffered rejected before write");
                await c.SelectModeAsync("Normal Video");await c.SetSettingAsync("HDR","ON");Check((await c.SettingAsync("Resolution")).Options.Contains("4K25 HDR"),"HDR labels refresh");
                await c.SetSettingAsync("HDR","OFF");await c.SetSettingAsync("Resolution","720P25");await Throws<CameraStateException>(()=>c.SetSettingAsync("HDR","ON"),"absentHDR isn't assumed OFF/bootstrap");
                await c.SetSettingAsync("Resolution","4K25 SuperView");Check((await c.SetSettingAsync("Resolution","4K25 SuperView")).Matched,"SuperView alias");
            });
            await Test("Success with ignored setting and time-lapse Auto coercion",async()=>
            {var f=new FakeCamera{IgnoreSetting=true};var c=Client(f);Check(!(await c.SetSettingAsync("Shutter","30Sec")).Matched,"success isn't readback");f.IgnoreSetting=false;await c.SelectModeAsync("Timelapse Photo");var r=await c.SetSettingAsync("Shutter","10Sec");Check(!r.Matched&&r.Accepted=="Auto","time-lapse actual Auto retained");});
            await Test("Existing recording, full storage and unverified operation refusal",async()=>
            {var f=new FakeCamera{State="20"};var c=Client(f);await Throws<CameraStateException>(()=>c.PhotoAsync(),"existing recording");Check(f.Mutations==0,"no mutation");f.State="21";f.FullStorage=true;await Throws<CameraStateException>(()=>c.PhotoAsync(),"full storage");Check(f.PhotoTriggers==0,"no trigger on fullSD");await Throws<CameraStateException>(()=>c.SelectModeAsync("Slow Motion"),"unverified mode");});
            await Test("Lost photo acknowledgement reconciles exactly once, temporary mode restores",async()=>
            {var f=new FakeCamera{LostPhotoReply=true};var c=Client(f);var r=await c.PhotoAsync("Raw Photo");Check(f.PhotoTriggers==1,"never duplicate trigger");Check(r.Files.Any(x=>x.Path.EndsWith(".DNG")),"hiddenDNG associated");Check(f.Mode=="Normal Photo"&&r.InitialModeRestored,"temporary mode restored");Check(r.Warnings.Length>0,"lost acknowledgement disclosed");});
            await Test("Unknown photo outcome blocks mutation until explicit stable reconciliation",async()=>
            {var f=new FakeCamera{LostPhotoReply=true,PhotoHasNoFile=true};var c=Client(f,1);await Throws<AmbiguousOperationException>(()=>c.PhotoAsync(),"unknown completion");Check(c.NeedsReconciliation&&f.PhotoTriggers==1,"latched/no duplicate");await Throws<CameraStateException>(()=>c.PhotoAsync(),"new mutation blocked");await c.ReconcileAsync();Check(!c.NeedsReconciliation,"explicit idle/stable reconciliation");});
            await Test("Caller cancellation after trigger preserves uncertainty",async()=>
            {var f=new FakeCamera{PhotoHasNoFile=true};var c=Client(f);using var cancel=new CancellationTokenSource(80);await Throws<AmbiguousOperationException>(()=>c.PhotoAsync(token:cancel.Token),"cancel sent photo");Check(c.NeedsReconciliation&&f.PhotoTriggers==1,"capture continues warning/latch");});
            await Test("Conflicting mutations, unsafe writes and failed restoration",async()=>
            {
                var f=new FakeCamera{PhotoHasNoFile=true};var c=Client(f);using var cancel=new CancellationTokenSource(150);var capture=c.PhotoAsync(token:cancel.Token);
                await Throws<CameraStateException>(()=>c.SetSettingAsync("Shutter","30Sec"),"conflicting write blocked");await Throws<AmbiguousOperationException>(()=>capture,"sent capture cancellation");Check(f.Mutations==1,"no competing mutation");
                var other=new FakeCamera();await Throws<CameraStateException>(()=>Client(other).SetSettingAsync("Format","YES"),"destructive setting absent from whitelist");Check(other.Mutations==0,"no destructive request");
                var restore=new FakeCamera{FailRestoration=true};await Throws<AmbiguousOperationException>(()=>Client(restore).PhotoAsync("Raw Photo"),"failed restore explicit");Check(restore.PhotoTriggers==1&&restore.Mode=="Raw Photo"&&restore.Files.Count==1,"original retained despite restore failure");
            });
            await Test("Catalog inclusive pagination41 and hidden companions",async()=>
            {var f=new FakeCamera();for(int i=0;i<41;i++)f.Add();var c=Client(f);Check((await c.MediaAsync()).Length==41,"all41");var pages=f.Requests.Where(r=>r.Endpoint=="getfilelistinfoios").Select(r=>(r.Parameters["-start"],r.Parameters["-end"])).ToArray();Check(pages.SequenceEqual(new[]{("1","20"),("21","40"),("41","41")}),"inclusive20-item pages");var raw=f.Add("RAWP");f.Bytes[raw.Path[..^4]+".DNG"]=[1,2];Check((await c.CompanionsAsync(raw)).Single().Size==2,"hidden HEAD metadata");f.RejectCompanion=true;await Throws<CameraException>(()=>c.CompanionsAsync(raw),"HEAD500 is not missing");});
            await Test("Night/time-lapse command routes and owned/external stop",async()=>
            {
                foreach(string mode in new[]{"Night Scene","Timelapse Photo","Timelapse Video","Normal Video"})
                {var f=new FakeCamera{Mode=mode,LostStartReply=true};var c=Client(f);await c.StartAsync();Check(c.OwnsRecording,"owned before start acknowledgement");await c.StopAsync();Check(!c.OwnsRecording&&f.RecordStarts==1&&f.RecordStops==1,"one start/stop");var write=f.Requests.First(r=>r.Parameters.GetValueOrDefault("-cmd")=="start");Check(write.Endpoint==(mode is "Night Scene" or "Timelapse Photo"?"photo":"record"),"route");if(write.Endpoint=="photo")Check(write.Parameters["-type"]=="phototimelapse","Night type");}
                var external=new FakeCamera{Mode="Normal Video",State="20"};var client=Client(external);await Throws<CameraStateException>(()=>client.StopAsync(),"external auto stop refused");Check(external.RecordStops==0,"external untouched");await client.StopAsync(true);Check(external.RecordStops==1,"explicit external stop");
            });
            await Test("Timed recording cancellation stops owned only and restores mode",async()=>
            {var f=new FakeCamera();var c=Client(f);using var cancel=new CancellationTokenSource(100);await Throws<OperationCanceledException>(()=>c.TimedAsync(10,"Normal Video",cancel.Token),"timed cancel");Check(f.RecordStarts==1&&f.RecordStops==1&&!c.OwnsRecording,"bounded owned cleanup");Check(f.Mode=="Normal Photo","temporary mode restored");});
            await Test("Companion HTTP errors preserve confirmed acquisition and temporary mode restoration",async()=>
            {
                var video=new FakeCamera{Mode="Timelapse Video",RejectVideoCompanion=true};var client=Client(video);
                var recorded=await client.TimedAsync(.01,"Normal Video");
                Check(recorded.Files.Length==1&&recorded.Files[0].Path.EndsWith(".MP4"),"confirmed video original retained");
                Check(recorded.Warnings.Any(w=>w.Contains("HTTP500")&&w.Contains("NORM")),"unknown video companion disclosed with original path");
                Check(recorded.InitialModeRestored&&video.Mode=="Timelapse Video"&&video.State=="21","temporary mode restored after confirmed stop");
                Check(!client.NeedsReconciliation&&!client.OwnsRecording&&video.RecordStarts==1&&video.RecordStops==1,"companion failure does not create trigger uncertainty or duplicate start/stop");
                var raw=new FakeCamera{Mode="Normal Video",RejectCompanion=true};var photoClient=Client(raw);var photo=await photoClient.PhotoAsync("Raw Photo");
                Check(photo.Files.Length==1&&photo.Warnings.Any(w=>w.Contains("HTTP500")),"RAW original retained with unresolved DNG warning");
                Check(photo.InitialModeRestored&&raw.Mode=="Normal Video"&&!photoClient.NeedsReconciliation&&raw.PhotoTriggers==1,"RAW failure does not block safe restoration or retrigger");
                await Throws<CameraException>(()=>photoClient.CompanionsAsync(raw.Files.Single()),"explicit companion query remains strict");
            });
            await Test("CLI optional companion lookup warns; original transfer errors still fail",async()=>
            {
                var f=new FakeCamera{Mode="Normal Video",RejectVideoCompanion=true};var original=f.Add("NORM",".MP4");
                var output=new StringWriter();var errors=new StringWriter();string dir=Path.Combine(Path.GetTempPath(),"XtuRemote-tests",Guid.NewGuid().ToString("N"));
                int code=await CliApplication.RunAsync(["--json","media","download",original.Path,dir],output,errors,factory:(o,l)=>new(o,f,l));
                Check(code==0&&errors.ToString().Contains("\"warning\"")&&errors.ToString().Contains("HTTP500"),"optional lookup emits explicit warning while original succeeds");
                Check(File.ReadAllBytes(Path.Combine(dir,Path.GetFileName(original.Path))).SequenceEqual(f.Bytes[original.Path]),"original downloaded before companion lookup");
                Check(JsonDocument.Parse(output.ToString()).RootElement.GetArrayLength()==1&&f.DownloadCalls==1,"completed transfer JSON survives companion failure without duplicate download");
                f.FailDownload=true;var failedErrors=new StringWriter();
                Check(await CliApplication.RunAsync(["--json","media","download",original.Path,Path.Combine(dir,"failed"),"--no-companions"],new StringWriter(),failedErrors,factory:(o,l)=>new(o,f,l))==6,"original transfer failure retains error exit");
                Check(failedErrors.ToString().Contains("\"error\"")&&!failedErrors.ToString().Contains("\"warning\""),"original failure is not downgraded to warning");
            });
            await Test("Gyro alias error does not suppress independent uppercase lookup",async()=>
            {
                var f=new FakeCamera{RejectLowerVideoCompanion=true};var video=f.Add("NORM",".MP4");f.Bytes[video.Path[..^4]+".GCSV"]=[4,5];
                var sidecars=await Client(f).CompanionsAsync(video);
                Check(sidecars.Length==1&&sidecars[0].Path.EndsWith(".GCSV"),"uppercase gyro sidecar confirmed despite lowercase error");
                f.RejectVideoCompanion=true;await Throws<CameraException>(()=>Client(f).CompanionsAsync(video),"all aliases unknown remain an error");
            });
            await Test("Time-lapse stopped before first interval reports no confirmed media",async()=>
            {var f=new FakeCamera{Mode="Timelapse Photo",StopHasNoFile=true};var c=Client(f,5);await c.StartAsync();var r=await c.StopAsync();Check(r.Files.Length==0&&r.Warnings.Length>0&&!c.OwnsRecording,"idle without false file-completion claim");});
            await Test("Download original digest, collision refusal/rename and partial failure",async()=>
            {
                string dir=Path.Combine(Path.GetTempPath(),"XtuRemote-tests",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
                var f=new FakeCamera();var c=Client(f);var file=f.Add();var r=await c.DownloadAsync(file,dir);Check(File.ReadAllBytes(r.LocalPath).SequenceEqual(new byte[]{1,2,3}),"original bytes");Check(r.Sha256==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(new byte[]{1,2,3})).ToLowerInvariant(),"digest");
                await Throws<IOException>(()=>c.DownloadAsync(file,dir),"collision refusal");var renamed=await c.DownloadAsync(file,dir,true);Check(renamed.LocalPath!=r.LocalPath&&File.ReadAllBytes(r.LocalPath).Length==3,"collision rename preserves");
                var next=f.Add();f.FailDownload=true;await Throws<CameraException>(()=>c.DownloadAsync(next,dir),"partial error");Check(!File.Exists(Path.Combine(dir,Path.GetFileName(next.Path)))&&Directory.GetFiles(dir,"*.partial-*").Length==1,"partial not promoted");
            });
            await Test("CLI help, mode/setting handling, JSON and errors",async()=>
            {
                var f=new FakeCamera();var o=new StringWriter();var e=new StringWriter();CameraClient Factory(CameraOptions options,Action<string> log)=>new(options,f,log);
                Check(await CliApplication.RunAsync(["help"],o,e,factory:Factory)==0&&f.Requests.Count==0,"offline help");o.GetStringBuilder().Clear();
                Check(await CliApplication.RunAsync(["--json","status"],o,e,factory:Factory)==0&&JsonDocument.Parse(o.ToString()).RootElement.GetProperty("state").GetString()=="21","status JSON");
                f.IgnoreSetting=true;Check(await CliApplication.RunAsync(["set","Shutter","30Sec"],new StringWriter(),e,factory:Factory)==4,"CLI readback mismatch exit");
                Check(await CliApplication.RunAsync(["--address","bad","status"],o,e,factory:Factory)==2,"usage address");Check(await CliApplication.RunAsync(["record","timed","NaN"],o,e,factory:Factory)==2,"finite duration");
                o.GetStringBuilder().Clear();Check(await CliApplication.RunAsync(["preview","url"],o,e,factory:Factory)==0&&o.ToString().Contains("/livestream/12"),"preview endpoint");
            });
            await Test("Actual loopback HTTP extraCR tolerance,404 and truncated download",HttpTests);
            await Test("Preview frame bounds, process freshness, stop/resource release",PreviewTests);
            int recordedIndex=Array.IndexOf(args,"--recorded-preview");
            if(recordedIndex>=0)
            {
                if(recordedIndex+1>=args.Length)throw new ArgumentException("--recorded-preview needs an operator-supplied local video path.");
                await Test("Actual FFmpeg decoding of operator-supplied recorded preview (offline)",()=>RecordedPreview(args[recordedIndex+1]));
            }
        }
        Tests().GetAwaiter().GetResult();
        // Actual STA construction/layout is separate from asynchronous camera simulation; no camera connection occurs.
        try
        {
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);var fake=new FakeCamera();using var form=new MainForm((options,log)=>new(options,fake,log));form.Show();Application.DoEvents();
            Check(form.Width>=1000&&form.Controls.Count>0,"form layout");
            Check(form.Text=="XTU Remote — because apparently the camera didn't need a phone after all","exact requested titlebar");
            IEnumerable<Control> Descendants(Control root)=>root.Controls.Cast<Control>().SelectMany(c=>new[]{c}.Concat(Descendants(c)));
            T Named<T>(string name) where T:Control=>Descendants(form).OfType<T>().Single(c=>c.AccessibleName==name);
            void Click(string text)=>Descendants(form).OfType<Button>().Single(b=>b.Text==text).PerformClick();
            void Pump(Func<bool> done)
            {var clock=Stopwatch.StartNew();while(!done()){Application.DoEvents();Thread.Sleep(10);if(clock.Elapsed.TotalSeconds>8)throw new Exception("GUI operation timeout");}Application.DoEvents();}
            Named<TextBox>("FFmpeg executable path").Text=""; // Explicitly prevent camera/RTSP traffic in the synthetic GUI test.
            Click("&Connect");Pump(()=>Named<ListView>("Actual current camera settings").Items.Count>0);
            var settings=Named<ListView>("Actual current camera settings");settings.Items.Cast<ListViewItem>().Single(i=>i.Text=="Resolution").Selected=true;
            Pump(()=>Named<ComboBox>("Currently offered setting values").Items.Count>0);
            Named<ComboBox>("Currently offered setting values").SelectedItem="50MP HDR(4:3)";Click("&Apply value");Pump(()=>fake.Menus["Normal Photo"]["Shutter"]=="Auto");
            Pump(()=>!Descendants(form).OfType<Button>().Single(b=>b.Text=="&Cancel waiting / transfer").Enabled);
            Check(settings.Items.Cast<ListViewItem>().Single(i=>i.Text=="Shutter").SubItems[1].Text=="Auto","GUI reflects automatic setting change");
            Click("Take photograph");Pump(()=>fake.PhotoTriggers==1);Pump(()=>!Descendants(form).OfType<Button>().Single(b=>b.Text=="&Cancel waiting / transfer").Enabled);
            Check(fake.PhotoTriggers==1,"GUI single capture");
            Descendants(form).OfType<TabControl>().Single().SelectedIndex=1;Application.DoEvents();Click("Refresh originals");Pump(()=>Named<ListView>("Native originals and confirmed companions").Items.Count==1);
            Check(fake.Requests.All(r=>r.Endpoint!="format"),"GUI doesn't expose destructive commands");
            Pump(()=>!Descendants(form).OfType<Button>().Single(b=>b.Text=="&Cancel waiting / transfer").Enabled);
            Descendants(form).OfType<TabControl>().Single().SelectedIndex=0;Application.DoEvents();
            Named<ComboBox>("Verified native mode").SelectedItem="Normal Video";Click("Select mode");Pump(()=>fake.Mode=="Normal Video");Pump(()=>!Descendants(form).OfType<Button>().Single(b=>b.Text=="&Cancel waiting / transfer").Enabled);
            Check(Named<ComboBox>("Verified native mode").Text=="Normal Video","GUI mode selector follows actual new mode");
            Click("Start native recording");Pump(()=>fake.RecordStarts==1);Pump(()=>!Descendants(form).OfType<Button>().Single(b=>b.Text=="&Cancel waiting / transfer").Enabled);
            Check(!Descendants(form).OfType<Button>().Single(b=>b.Text=="Take photograph").Enabled,"GUI prevents photo during recording");
            Click("Stop native acquisition");Pump(()=>fake.RecordStops==1);Pump(()=>!Descendants(form).OfType<Button>().Single(b=>b.Text=="&Cancel waiting / transfer").Enabled);
            Check(fake.State=="21"&&fake.Files.Count==2,"GUI native recording stops and associates output");
            using var image=new Bitmap(form.Width,form.Height);form.DrawToBitmap(image,new(0,0,image.Width,image.Height));
            Directory.CreateDirectory("artifacts");image.Save("artifacts/gui-disconnected.png");
            Pump(()=>!Descendants(form).OfType<Button>().Single(b=>b.Text=="&Cancel waiting / transfer").Enabled);
            fake.DelayReadsMs=500;Click("&Refresh status");Pump(()=>Descendants(form).OfType<Button>().Single(b=>b.Text=="&Cancel waiting / transfer").Enabled);
            form.Close();Pump(()=>form.IsDisposed);Check(form.IsDisposed,"GUI closes while cancelling an in-flight read without restarting preview");
            results.Add(new{name="Native Windows GUI with synthetic status/settings/photo/video/media/shutdown",status="passed"});Console.WriteLine("PASS Native Windows GUI with synthetic status/settings/photo/video/media/shutdown");
        }
        catch(Exception e){results.Add(new{name="Native Windows form construction/layout",status="FAILED",error=e.ToString()});Console.Error.WriteLine("FAIL form: "+e.Message);}
        Directory.CreateDirectory("artifacts");int failures=results.Count(r=>JsonSerializer.Serialize(r).Contains("FAILED",StringComparison.Ordinal));
        File.WriteAllText("artifacts/test-results.json",JsonSerializer.Serialize(new{utc=DateTimeOffset.UtcNow,assertions,failures,tests=results,hardwareAccepted=false},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"{assertions} assertions; {failures} failing test groups. Hardware acceptance NOT claimed.");return failures==0?0:1;
    }
    static async Task<int> ServeOnce(TcpListener listener,string response)
    {
        using var socket=await listener.AcceptTcpClientAsync();using var stream=socket.GetStream();var one=new byte[1];int lf=0;
        while(lf<2){if(await stream.ReadAsync(one)==0)break;if(one[0]=='\n')lf++;else if(one[0]!='\r')lf=0;}
        await stream.WriteAsync(Encoding.UTF8.GetBytes(response));return 0;
    }
    static async Task HttpTests()
    {
        using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();int port=((IPEndPoint)listener.LocalEndpoint).Port;
        var transport=new HttpCameraTransport(new("127.0.0.1",Port:port));
        var server=ServeOnce(listener,"HTTP/1.0 200 OK\r\r\nContent-Length: 7\r\r\n\r\r\nSuccess");Check(await transport.GetAsync("/cgi-bin/hi3510/photo.cgi?&-type=photo",1,default)=="Success","extraCR");await server;
        server=ServeOnce(listener,"HTTP/1.0 404 Not Found\r\nContent-Length: 0\r\n\r\n");Check(await transport.HeadAsync("sd/DCIM/100XTUDV/RAWP0001.DNG",default) is null,"HEAD404");await server;
        async Task SidecarFallback(string getStatus,string length,Func<Task> check)
        {
            async Task Respond()
            {
                foreach(string method in new[]{"HEAD","GET"})
                {
                    using var socket=await listener.AcceptTcpClientAsync();using var stream=socket.GetStream();using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
                    string? line=await reader.ReadLineAsync();Check(line==$"{method} /sd/DCIM/100XTUDV/NORM0001.gcsv HTTP/1.0","sidecar fallback stays on exact media URL");
                    while(!string.IsNullOrEmpty(await reader.ReadLineAsync())){}
                    string status=method=="HEAD"?"500 Internal Server Error":getStatus;
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.0 {status}\r\nContent-Length: {(method=="HEAD"?"0":length)}\r\n\r\n"));
                }
            }
            var replies=Respond();await check();await replies;
        }
        await SidecarFallback("200 OK","7",async()=>Check(await transport.HeadAsync("sd/DCIM/100XTUDV/NORM0001.gcsv",default)==7,"GET metadata recovers broken sidecar HEAD"));
        await SidecarFallback("404 Not Found","0",async()=>Check(await transport.HeadAsync("sd/DCIM/100XTUDV/NORM0001.gcsv",default) is null,"GET404 confirms absence independently of HEAD500"));
        await SidecarFallback("500 Internal Server Error","0",()=>Throws<CameraException>(()=>transport.HeadAsync("sd/DCIM/100XTUDV/NORM0001.gcsv",default),"HEAD500 plus GET500 remains unknown"));
        server=ServeOnce(listener,"HTTP/1.0 200 OK\r\nContent-Length: 4\r\n\r\nX");string dir=Path.Combine(Path.GetTempPath(),"XtuRemote-tests",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
        await Throws<CameraException>(()=>transport.DownloadAsync("sd/DCIM/100XTUDV/SING0001.JPG",Path.Combine(dir,"test.partial"),4,null,default),"truncated body");await server;
        server=ServeOnce(listener,"HTTP/1.0 200 OK\r\nContent-Length: 1\r\nContent-Length: 2\r\n\r\nX");await Throws<CameraException>(()=>transport.GetAsync("/test",1,default),"conflicting lengths");await server;
        async Task Delayed(){using var socket=await listener.AcceptTcpClientAsync();await Task.Delay(1300);}
        var delayed=Delayed();await Throws<CameraException>(()=>transport.GetAsync("/test",1,default),"finite HTTP deadline");await delayed;
    }
    static async Task PreviewTests()
    {
        await Throws<IOException>(()=>PreviewPlayer.ReadBmpAsync(new MemoryStream(new byte[14]),default),"bad frame");
        string executable=Environment.ProcessPath!;
        ProcessStartInfo Start(string _,string __)
        {var p=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};p.ArgumentList.Add("--preview-helper");p.ArgumentList.Add("--stall");return p;}
        await using var player=new PreviewPlayer(Start);var received=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);player.Frame+=_=>received.TrySetResult();
        await player.StartAsync(executable,"rtsp://127.0.0.1/test");await received.Task.WaitAsync(TimeSpan.FromSeconds(5));Check(player.IsLive,"fresh decoded frame");
        await Task.Delay(3200);Check(!player.IsLive&&player.IsRunning,"stale never labelled live");await player.StopAsync();Check(!player.IsRunning&&!player.IsLive,"stop/resources");
    }
    static async Task RecordedPreview(string file)
    {
        // Optional local-input test. No recorded media is bundled or required by the ordinary synthetic suite.
        if(!File.Exists(file))throw new FileNotFoundException("Recorded preview test input is missing.");
        string executable=MainForm.FindFfmpeg();if(!File.Exists(executable))throw new FileNotFoundException("Optional recorded-preview test requires operator-installedFFmpeg.");
        string before=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(file)));
        ProcessStartInfo Start(string exe,string _)
        {
            var p=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
            foreach(string a in new[]{"-hide_banner","-loglevel","warning","-nostdin","-re","-i",Path.GetFullPath(file),"-an","-vf","fps=15,scale=960:-2","-pix_fmt","bgr24","-c:v","bmp","-f","image2pipe","pipe:1"})p.ArgumentList.Add(a);
            return p;
        }
        await using var player=new PreviewPlayer(Start);var ready=new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);int frames=0;
        player.Frame+=bytes=>{if(Interlocked.Increment(ref frames)>=3)ready.TrySetResult(bytes);};
        await player.StartAsync(executable,"rtsp://127.0.0.1/offline-test-placeholder");var bmp=await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
        using(var stream=new MemoryStream(bmp,false))using(var decoded=Image.FromStream(stream))Check(decoded.Width==960&&decoded.Height>0,"actual decoder BMP display dimensions");
        Check(player.IsLive&&frames>=3,"real FFmpeg decoded fresh display frames");await player.StopAsync();Check(!player.IsRunning&&!player.IsLive,"real decoder stopped");
        string after=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(file)));
        Check(before==after,"recorded original unchanged");
    }
}
