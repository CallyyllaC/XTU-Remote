using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XtuRemote.Core;

/// <summary>Parses the observed camera CGI dialect without executing JavaScript.</summary>
/// <remarks>Hardware responses use var-name/quoted-string assignments, literal Success, or a JSON catalog array.
/// The format was physically observed on firmware20.8.6.1.20261119.G; this parser's new implementation is tested synthetically.</remarks>
public sealed record CgiReply(Dictionary<string,string> Values, CameraMedia[] Files, bool Acknowledged)
{
    /// <summary>Parse UTF-8 CGI body text. Nonzero SvrFuncResult, malformed arrays and conflicting duplicate fields are errors.</summary>
    /// <remarks>Menu lists use commas within quoted strings. They are interpreted only by the calling operation.
    /// An empty/unknown mutation reply is not a positive acknowledgement; it must be reconciled.</remarks>
    public static CgiReply Parse(string body)
    {
        var error=Regex.Match(body,"SvrFuncResult\\s*=\\s*\"([^\"]*)\"");
        if(error.Success && error.Groups[1].Value!="0")
            throw new CameraRejectedException("Camera CGI result "+error.Groups[1].Value+" (for example,-2222 means unavailable in this mode/configuration).");
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        try
        {
            foreach(Match m in Regex.Matches(body,"\\bvar\\s+(\\w+)\\s*=\\s*(\"(?:\\\\.|[^\"\\\\])*\")\\s*;"))
            {
                string name=m.Groups[1].Value,value=JsonSerializer.Deserialize<string>(m.Groups[2].Value)!;
                if(values.TryGetValue(name,out var old) && old!=value)throw new CameraException("Conflicting CGI field "+name);
                values[name]=value;
            }
            var files=new List<CameraMedia>();
            if(body.TrimStart().StartsWith('['))
            {
                using var json=JsonDocument.Parse(body);
                foreach(var entry in json.RootElement.EnumerateArray())
                {
                    string Field(string key)=>entry.TryGetProperty(key,out var value)?value.ToString():"";
                    if(!long.TryParse(Field("size"),NumberStyles.Integer,CultureInfo.InvariantCulture,out long size)||size<0)
                        throw new CameraException("Catalog file size is not a nonnegative byte count.");
                    string path=Field("path");HttpCameraTransport.MediaUrlPath(path);
                    string role=Path.GetExtension(path).ToUpperInvariant() switch
                    {".LRV" or ".THM"=>"preview sidecar (not original)",".GCSV"=>"gyro sidecar",".DNG"=>"RAW original",_=>"original"};
                    files.Add(new(path,size,Field("create"),role));
                }
            }
            return new(values,files.ToArray(),body.Trim()=="Success" || error.Success && error.Groups[1].Value=="0");
        }
        catch(JsonException e){throw new CameraException("Malformed camera CGI string or catalog JSON.",e);}
        catch(InvalidOperationException e){throw new CameraException("Catalog is not the expected array/object structure.",e);}
    }

    /// <summary>Decode getprimarymenuitem's parallel item/cur lists. Misalignment is not silently truncated.</summary>
    /// <remarks>Read again after every change:HDR can renameResolution/remove controls,50MP resetsShutter,
    /// and advertised Timelapse Photo shutter changes may returnSuccess yet remainAuto.</remarks>
    public Dictionary<string,string> Menu()
    {
        string[] names=Required("item").Split(',',StringSplitOptions.RemoveEmptyEntries),current=Required("cur").Split(',');
        if(names.Length==0||names.Length!=current.Length||names.Distinct().Count()!=names.Length)
            throw new CameraException("Camera menu item/cur lists are empty, duplicated or misaligned.");
        return names.Zip(current).ToDictionary(x=>x.First,x=>x.Second,StringComparer.Ordinal);
    }
    /// <summary>Require a response field; an HTML error page or partial response must not look like a valid empty setting.</summary>
    public string Required(string key)=>Values.TryGetValue(key,out var value)?value:throw new CameraException("Missing camera CGI field: "+key);
}
