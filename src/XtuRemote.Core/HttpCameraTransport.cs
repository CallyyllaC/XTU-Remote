using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace XtuRemote.Core;

/// <summary>A small testing seam, not a general camera SDK. Implementations never retry writes or triggers.</summary>
public interface ICameraTransport
{
    /// <summary>GET a complete CGI path, using the supplied finite deadline. Returns body text, not evaluated script.</summary>
    Task<string> GetAsync(string path,int timeoutSeconds,CancellationToken token);
    /// <summary>Read SD length via HEAD; gyro-sidecar HEAD500 may use headers from GET at the same URL. Only404 means absent.</summary>
    Task<long?> HeadAsync(string cameraPath,CancellationToken token);
    /// <summary>Copy original bytes into an already selected local partial file, checking expected length and returning SHA256.</summary>
    Task<string> DownloadAsync(string cameraPath,string partialPath,long expectedBytes,IProgress<TransferProgress>? progress,CancellationToken token);
}

/// <summary>HTTP/1.0 over scoped TCP connections for the experimentally observed CGI/SD server.</summary>
/// <remarks>The camera's responses previously caused strict HTTP-client interoperability problems. This bounded
/// implementation tolerates extraCR beforeLF, but still validates status, lengths and header bounds.
/// No cookies/authentication, Wi-Fi changes, redirects, remote deletion or automatic retries are implemented here.
/// Wire behaviour was physically verified previously; this refactored transport awaits application hardware acceptance.</remarks>
public sealed class HttpCameraTransport : ICameraTransport
{
    readonly CameraOptions options;
    /// <summary>Use an explicit IPv4 address. Port is configurable for synthetic loopback tests; native hardware used80.</summary>
    public HttpCameraTransport(CameraOptions options)
    {
        if(!IPAddress.TryParse(options.Address,out var ip)||ip.AddressFamily!=AddressFamily.InterNetwork)
            throw new ArgumentException("Use the camera's IPv4 address, for example192.168.1.1.");
        if(options.Port is <1 or >65535 || options.ReadTimeoutSeconds is <1 or >120 || options.CaptureTimeoutSeconds is <1 or >3600 || options.TransferTimeoutSeconds is <1 or >86400)
            throw new ArgumentException("Timeouts/port outside documented bounds.");
        this.options=options;
    }

    sealed class Response(TcpClient client,Dictionary<string,string> headers,int status) : IAsyncDisposable
    {
        public NetworkStream Stream {get;}=client.GetStream();
        public int Status {get;}=status;
        public long? Length {get;}=headers.TryGetValue("Content-Length",out var text)
            ? long.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out long n)&&n>=0?n:throw new CameraException("Invalid Content-Length."):null;
        public ValueTask DisposeAsync(){client.Dispose();return ValueTask.CompletedTask;}
    }

    // New socket per request matches Connection:close and avoids stale connections after native mode changes.
    // Header bytes are bounded independently of body bytes; no permissive redirect can send a capture elsewhere.
    /// <summary>Open a scoped HTTP/1.0 connection, send the already-encoded path and validate a bounded response header.</summary>
    /// <remarks>ExtraCR beforeLF was observed; status/length conflicts and unexpected transfer encoding remain errors.
    /// Caller controls finite cancellation. No redirects/retries or persistent socket survive camera mode changes.</remarks>
    async Task<Response> OpenAsync(string method,string path,CancellationToken token)
    {
        if(!path.StartsWith('/')||path.Any(c=>c is '\r' or '\n' or ' '))throw new CameraException("Unsafe HTTP request path.");
        var client=new TcpClient(AddressFamily.InterNetwork);
        try
        {
            await client.ConnectAsync(IPAddress.Parse(options.Address),options.Port,token);
            NetworkStream stream=client.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"{method} {path} HTTP/1.0\r\nHost: {options.Address}\r\nConnection: close\r\n\r\n"),token);
            using var header=new MemoryStream();byte[] one=new byte[1];int consecutiveLf=0;
            while(consecutiveLf<2)
            {
                if(await stream.ReadAsync(one,token)==0)throw new CameraException("Camera closed an incomplete HTTP header.");
                header.WriteByte(one[0]);
                if(one[0]=='\n')consecutiveLf++;else if(one[0]!='\r')consecutiveLf=0;
                if(header.Length>65536)throw new CameraException("Camera HTTP header exceeds64KiB.");
            }
            string[] lines=Encoding.ASCII.GetString(header.ToArray()).Replace("\r","").Split('\n');
            var match=Regex.Match(lines[0],@"\AHTTP/1\.[01] (\d{3})(?: |$)");
            if(!match.Success)throw new CameraException("Invalid camera HTTP status line.");
            var fields=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(string line in lines.Skip(1).Where(s=>s.Length>0))
            {
                int colon=line.IndexOf(':');if(colon<=0)throw new CameraException("Malformed camera HTTP header field.");
                string key=line[..colon].Trim(),value=line[(colon+1)..].Trim();
                if(fields.TryGetValue(key,out var old)&&key.Equals("Content-Length",StringComparison.OrdinalIgnoreCase)&&old!=value)
                    throw new CameraException("Conflicting Content-Length headers.");
                fields[key]=value;
            }
            if(fields.ContainsKey("Transfer-Encoding"))throw new CameraException("Unexpected transfer encoding; only verified length/connection-close responses are supported.");
            return new(client,fields,int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture));
        }
        catch{client.Dispose();throw;}
    }

    /// <inheritdoc />
    /// <remarks>Read operations may be retried once by CameraClient, never here. A mutation GET must remain single-shot.
    /// The observed body is small;8MiB maximum prevents an unexpected endless response. Timeout after a sent mutation is ambiguous.</remarks>
    public async Task<string> GetAsync(string path,int timeoutSeconds,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try
        {
            await using var response=await OpenAsync("GET",path,deadline.Token);
            if(response.Status!=200)throw new CameraException("Camera HTTP status "+response.Status+" for "+path);
            if(response.Length>8*1024*1024)throw new CameraException("CGI response exceeds8MiB.");
            using var body=new MemoryStream();byte[] buffer=new byte[16384];
            while(response.Length is null || body.Length<response.Length)
            {
                int count=await response.Stream.ReadAsync(buffer.AsMemory(0,response.Length is long length?(int)Math.Min(buffer.Length,length-body.Length):buffer.Length),deadline.Token);
                if(count==0)break;body.Write(buffer,0,count);
                if(body.Length>8*1024*1024)throw new CameraException("CGI response exceeds8MiB.");
            }
            if(response.Length is long expected&&body.Length!=expected)throw new CameraException("Truncated CGI body.");
            return new UTF8Encoding(false,true).GetString(body.ToArray());
        }
        catch(OperationCanceledException e) when(!token.IsCancellationRequested){throw new CameraException("Camera HTTP deadline expired; a sent mutation may have executed.",e);}
        catch(SocketException e){throw new CameraException("Camera connection failed. Check direct camera Wi-Fi and address.",e);}
        catch(DecoderFallbackException e){throw new CameraException("Camera body is not valid UTF-8.",e);}
    }

    /// <summary>Validate an original SD path and encode each segment, preserving directory structure.</summary>
    /// <remarks>Catalog paths physically used sd/DCIM/100XTUDV/NAME. Dots as whole segments, alternate schemes,
    /// backslashes and query fragments are rejected. Original endpoints are /sd/..., not an LRV/preview substitution.</remarks>
    public static string MediaUrlPath(string path)
    {
        if(!Regex.IsMatch(path,@"\Asd/(?:[A-Za-z0-9_. -]+/)*[A-Za-z0-9_. -]+\z")||path.Split('/').Any(p=>p is "." or ".."))
            throw new CameraException("Unsafe camera SD media path.");
        return "/"+string.Join('/',path.Split('/').Select(Uri.EscapeDataString));
    }

    /// <inheritdoc />
    /// <remarks>HiddenRAWP*.DNG and gyro sidecars can exist even when getfilecount/getfilelistinfoios omit them.
    /// HEAD was physically verified. Nomad gyro-sidecar HEAD500 has a bounded same-URL GET-header fallback,
    /// regression-tested offline; camera revalidation is pending. Only an actual404 establishes absence.
    /// No Range, alternate endpoint, redirect, CGI command or camera write is introduced.</remarks>
    public async Task<long?> HeadAsync(string cameraPath,CancellationToken token)
    {
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(options.ReadTimeoutSeconds));
        try
        {
            await using var response=await OpenAsync("HEAD",MediaUrlPath(cameraPath),deadline.Token);
            if(response.Status==404)return null;
            if(response.Status==500&&cameraPath.EndsWith(".gcsv",StringComparison.OrdinalIgnoreCase))
            {
                // Release the failed HEAD socket before the same finite-deadline
                // GET. Only read metadata here; DownloadAsync still validates GET
                // length and streams the actual original bytes into a partial.
                await response.DisposeAsync();
                await using var fallback=await OpenAsync("GET",MediaUrlPath(cameraPath),deadline.Token);
                if(fallback.Status==404)return null;
                if(fallback.Status!=200||fallback.Length is not >0)
                    throw new CameraException($"Media HEAD returned HTTP500 and same-URL GET returned HTTP {fallback.Status} without confirmed media length for {cameraPath}. Companion presence remains unknown.");
                return fallback.Length;
            }
            if(response.Status!=200)throw new CameraException("Media HEAD returned HTTP "+response.Status+" for "+cameraPath);
            if(response.Length is not >0)throw new CameraException("Media HEAD has no positive original length.");
            return response.Length;
        }
        catch(OperationCanceledException e) when(!token.IsCancellationRequested){throw new CameraException("Media HEAD timed out; companion presence is unknown.",e);}
        catch(SocketException e){throw new CameraException("Media HEAD connection failed.",e);}
    }

    /// <inheritdoc />
    /// <remarks>No retry/resume or re-encoding occurs. HEAD/catalog size must agree with GET Content-Length and copied length.
    /// Partial files remain explicitly named on failure/cancellation. SHA256 is a local checksum, not a camera-provided signature.
    /// Physical original GET/length matching was verified; this new streaming/cancellation implementation awaits acceptance.</remarks>
    public async Task<string> DownloadAsync(string cameraPath,string partialPath,long expectedBytes,IProgress<TransferProgress>? progress,CancellationToken token)
    {
        using var total=CancellationTokenSource.CreateLinkedTokenSource(token);total.CancelAfter(TimeSpan.FromSeconds(options.TransferTimeoutSeconds));
        using var idle=CancellationTokenSource.CreateLinkedTokenSource(total.Token);
        try
        {
            idle.CancelAfter(TimeSpan.FromSeconds(options.ReadTimeoutSeconds));
            await using var response=await OpenAsync("GET",MediaUrlPath(cameraPath),idle.Token);
            if(response.Status!=200||response.Length!=expectedBytes)throw new CameraException("Original GET status/length differs from confirmed catalog/HEAD.");
            await using var output=new FileStream(partialPath,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,true);
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[65536];long written=0;
            while(written<expectedBytes)
            {
                idle.CancelAfter(TimeSpan.FromSeconds(options.ReadTimeoutSeconds));
                int count=await response.Stream.ReadAsync(buffer.AsMemory(0,(int)Math.Min(buffer.Length,expectedBytes-written)),idle.Token);
                if(count==0)throw new CameraException("Original transfer ended early; partial file retained.");
                await output.WriteAsync(buffer.AsMemory(0,count),total.Token);hash.AppendData(buffer,0,count);written+=count;
                progress?.Report(new(written,expectedBytes));
            }
            await output.FlushAsync(total.Token);return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
        }
        catch(OperationCanceledException e) when(!token.IsCancellationRequested){throw new CameraException("Original download exceeded its total/idle deadline; partial file retained.",e);}
        catch(SocketException e){throw new CameraException("Original download connection failed; partial file retained.",e);}
    }
}
