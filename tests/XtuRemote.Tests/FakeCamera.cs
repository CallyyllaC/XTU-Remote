using System.Text.Json;
using XtuRemote.Core;

// Synthetic response shapes, independently authored for tests. No copied private logs, identity or media.
internal sealed class FakeCamera : ICameraTransport
{
    public string Mode="Normal Photo";
    public string State="21";
    public int PhotoTriggers,RecordStarts,RecordStops,Mutations,DownloadCalls;
    public bool LostPhotoReply,PhotoHasNoFile,LostStartReply,IgnoreSetting,RejectCompanion,RejectVideoCompanion,RejectLowerVideoCompanion,FailDownload,FullStorage,FailRestoration,StopHasNoFile;
    public int ReadFailures;
    public int DelayReadsMs;
    public List<(string Endpoint,Dictionary<string,string> Parameters)> Requests=[];
    public List<CameraMedia> Files=[];
    public Dictionary<string,byte[]> Bytes=[];
    public Dictionary<string,Dictionary<string,string>> Menus=new()
    {
        ["Normal Photo"]=new(){["Resolution"]="12MP HDR(4:3)",["Shutter"]="10Sec",["HDR"]="ON"},
        ["Raw Photo"]=new(){["Resolution"]="12MP(4:3)",["Shutter"]="Auto",["ISO"]="Auto"},
        ["Long Exposure"]=new(){["Resolution"]="12MP HDR(4:3)",["Shutter"]="10Sec"},
        ["Normal Video"]=new(){["Resolution"]="4K25",["HDR"]="OFF",["Gyro EIS"]="OFF"},
        ["Night Scene"]=new(){["Resolution"]="4K25 HDR"},
        ["Timelapse Photo"]=new(){["Resolution"]="12MP HDR(4:3)",["Shutter"]="Auto",["Time Lapse"]="30Sec"},
        ["Timelapse Video"]=new(){["Resolution"]="4K25",["Time Lapse"]="30Sec"}
    };
    static string Vars(params (string,string)[] fields)=>string.Join('\n',fields.Select(p=>"var "+p.Item1+"="+JsonSerializer.Serialize(p.Item2)+";"));
    public static string Values(Dictionary<string,string> fields)=>Vars(fields.Select(p=>(p.Key,p.Value)).ToArray());
    public async Task<string> GetAsync(string path,int timeoutSeconds,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();var parts=path.Split('?',2);string endpoint=parts[0].Split('/').Last().Replace(".cgi","");
        var p=parts.Length==1?new Dictionary<string,string>():parts[1].TrimStart('&').Split('&',StringSplitOptions.RemoveEmptyEntries).Select(s=>s.Split('=',2)).ToDictionary(a=>Uri.UnescapeDataString(a[0]),a=>Uri.UnescapeDataString(a[1]));
        Requests.Add((endpoint,p));string mode=p.GetValueOrDefault("-workmode",Mode);
        if(endpoint.StartsWith("get",StringComparison.Ordinal)&&DelayReadsMs>0)await Task.Delay(DelayReadsMs,token);
        if(endpoint.StartsWith("get",StringComparison.Ordinal)&&ReadFailures-->0)throw new CameraException("Synthetic transient read failure");
        string Body()
        {
            switch(endpoint)
            {
                case "getdeviceattr":return Vars(("name","Synthetic S7 Pro Max"),("softversion","20.8.6.1.20261119.G"));
                case "getcurworkmode":return Vars(("workmode",Mode));
                case "getcurallinfo":return Vars(("mode",Mode),("state",State),("pasttime","0"));
                case "getbatterycapacity":return Vars(("capacity","75"),("charge","1"),("ac","1"));
                case "getsdstate":return Vars(("sdstate","SDOK"),("total","100 MB"),("used",FullStorage?"100 MB":"1 MB"));
                case "getallworkmode":return Vars(("photo","Normal Photo,Raw Photo,Long Exposure,Timelapse Photo,Timing Photo"),("video","Normal Video,Night Scene,Timelapse Video,Slow Motion"));
                case "getprimarymenuitem":return Vars(("item",string.Join(',',Menus[mode].Keys)),("cur",string.Join(',',Menus[mode].Values)));
                case "getsecondmenuitem":
                    string name=p["-name"];if(!Menus[mode].ContainsKey(name))return Vars(("SvrFuncResult","-2222"));
                    string choices=name switch
                    {
                        "Resolution"=>mode.Contains("Photo")?"12MP HDR(4:3),50MP HDR(4:3)":Menus[mode].GetValueOrDefault("HDR")=="ON"?"4K25 HDR,1080P25 HDR":"4K25,1080P25,720P25,4K25 SuperView",
                        "HDR"=>"OFF,ON",
                        "Shutter"=>Menus[mode]["Resolution"].StartsWith("50MP",StringComparison.Ordinal)?"Auto":"Auto,1Sec,10Sec,30Sec",
                        "Gyro EIS"=>"OFF,Super,Gyro Flow",_=>Menus[mode][name]
                    };return Vars(("item",choices),("value",Menus[mode][name]));
                case "setcurworkmode":Mutations++;if(FailRestoration&&mode=="Normal Photo"&&PhotoTriggers>0)return Vars(("SvrFuncResult","-2222"));Mode=mode;return "Success";
                case "setcurparameter":
                    Mutations++;string key=p["-name"],value=p["-value"];if(IgnoreSetting)return "Success";
                    if(mode=="Timelapse Photo"&&key=="Shutter")value="Auto";
                    Menus[mode][key]=value;
                    if(key=="Resolution"&&value.StartsWith("50MP",StringComparison.Ordinal))Menus[mode]["Shutter"]="Auto";
                    if(key=="HDR")Menus[mode]["Resolution"]=value=="ON"?"4K25 HDR":"4K25";
                    if(mode=="Normal Video"&&key=="Resolution")
                    {if(value=="720P25"||value.Contains("SuperView",StringComparison.Ordinal))Menus[mode].Remove("HDR");else Menus[mode].TryAdd("HDR","OFF");if(value=="4K25 SuperView")Menus[mode][key]="4K25S";}
                    return "Success";
                case "getfilecount":return Vars(("count",Files.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                case "getfilelistinfoios":return JsonSerializer.Serialize(Files.AsEnumerable().Reverse().Skip(int.Parse(p["-start"])-1).Take(int.Parse(p["-end"])-int.Parse(p["-start"])+1).Select(f=>new{path=f.Path,size=f.Size.ToString(),time="0",create="synthetic"}));
                case "photo" when p.GetValueOrDefault("-type")=="photo":
                    PhotoTriggers++;Mutations++;if(!PhotoHasNoFile)
                    {var file=Add(Mode=="Raw Photo"?"RAWP":"SING",".JPG");if(Mode=="Raw Photo")Bytes[file.Path[..^4]+".DNG"]=[4,5,6,7];}
                    if(LostPhotoReply)throw new CameraException("Synthetic lost trigger acknowledgement");return "Success";
                case "record":case "photo":
                    Mutations++;
                    if(p["-cmd"]=="start"){RecordStarts++;State="20";if(LostStartReply)throw new CameraException("Synthetic lost recording-start reply");}
                    else{RecordStops++;State="21";if(!StopHasNoFile)Add(Mode=="Night Scene"?"NIHT":"NORM",Mode=="Timelapse Photo"?".JPG":".MP4");}
                    return "Success";
                default:throw new InvalidOperationException("Unexpected synthetic endpoint: "+endpoint);
            }
        }
        return Body();
    }
    public CameraMedia Add(string prefix="SING",string extension=".JPG")
    {string path=$"sd/DCIM/100XTUDV/{prefix}{Files.Count+1:D4}{extension}";byte[] bytes=[1,2,3];Bytes[path]=bytes;var file=new CameraMedia(path,bytes.Length,"synthetic");Files.Add(file);return file;}
    public Task<long?> HeadAsync(string path,CancellationToken token)
    {token.ThrowIfCancellationRequested();if(RejectCompanion&&path.EndsWith(".DNG",StringComparison.Ordinal)||RejectVideoCompanion&&path.EndsWith(".gcsv",StringComparison.OrdinalIgnoreCase)||RejectLowerVideoCompanion&&path.EndsWith(".gcsv",StringComparison.Ordinal))throw new CameraException("Synthetic HTTP500 HEAD");return Task.FromResult(Bytes.TryGetValue(path,out var data)?(long?)data.Length:null);}
    public async Task<string> DownloadAsync(string path,string partial,long expected,IProgress<TransferProgress>? progress,CancellationToken token)
    {
        DownloadCalls++;await File.WriteAllBytesAsync(partial,FailDownload?[1]:Bytes[path],token);
        if(FailDownload)throw new CameraException("Synthetic truncated transfer");progress?.Report(new(expected,expected));return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Bytes[path])).ToLowerInvariant();
    }
}
