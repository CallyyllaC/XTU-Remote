namespace XtuRemote.Core;

/// <summary>Connection and finite waiting limits. The address is the camera, not an automatic discovery target.</summary>
public sealed record CameraOptions(string Address = "192.168.1.1", int ReadTimeoutSeconds = 10,
    int CaptureTimeoutSeconds = 180, int TransferTimeoutSeconds = 600, int Port = 80)
{
    /// <summary>The physically verified monitoring stream; it is not a native photographic original.</summary>
    public string PreviewUrl => $"rtsp://{Address}:554/livestream/12";
}

/// <summary>An original catalog entry or an independently HEAD-confirmed hidden companion. Size is bytes.</summary>
public sealed record CameraMedia(string Path, long Size, string Created = "", string Role = "original");
/// <summary>A reported mode, with the operation whitelist kept distinct from a capability advertisement.</summary>
public sealed record CameraMode(string Name, bool OperationVerified)
{
    /// <summary>The flag identifies a historical operation mapping, not hardware acceptance on the connected device.</summary>
    public string VerificationScope=>"Mapping observed on S7 Pro Max firmware20.8.6.1.20261119.G; this application's hardware acceptance and other firmware compatibility remain unverified.";
}
/// <summary>The currently reported options, never a cached cross-mode list.</summary>
public sealed record CameraSetting(string Name, string Current, string[] Options, bool WriteVerified);
/// <summary>Reported state codes:21 idle,20 recording in the verified firmware; other codes are not guessed.</summary>
public sealed record CameraStatus(string Mode, string State, string Elapsed, Dictionary<string,string> Battery,
    Dictionary<string,string> Storage)
{
    /// <summary>True only for the experimentally observed idle code.</summary>
    public bool IsIdle => State == "21";
    /// <summary>Only experimentally observed codes are named; unknown codes remain explicitly unknown.</summary>
    public string StateDescription => State switch { "21"=>"Idle", "20"=>"Recording", _=>"Unknown state" };
}
/// <summary>Readback, including automatic dependent-setting changes, is the outcome; HTTP success alone is not.</summary>
public sealed record SettingChange(string Name, string Requested, string Accepted, bool Matched,
    Dictionary<string,string> CurrentSettings, Dictionary<string,string> AutomaticChanges);
/// <summary>File association is verified from stable catalog entries; it is not an image-quality judgement.</summary>
public sealed record AcquisitionResult(string Mode, string Outcome, CameraMedia[] Files,
    Dictionary<string,string> Settings, string[] Warnings, bool InitialModeRestored);
/// <summary>A local original-byte transfer verified by length, with a local SHA256 (the camera supplies no digest).</summary>
public sealed record DownloadResult(string CameraPath, string LocalPath, long Bytes, string Sha256);
/// <summary>Bounded transfer progress; TotalBytes comes from confirmed camera length.</summary>
public sealed record TransferProgress(long Bytes, long TotalBytes);

/// <summary>A protocol/communication failure. No mutation is retried because this exception was raised.</summary>
public class CameraException(string message, Exception? inner = null) : IOException(message,inner);
/// <summary>A camera-reported CGI rejection, preserved separately from transport failure.</summary>
public sealed class CameraRejectedException(string message) : CameraException(message);
/// <summary>A conflicting operation, unsupported native choice, or unsafe state prevented mutation.</summary>
public sealed class CameraStateException(string message) : InvalidOperationException(message);
/// <summary>A sent trigger or failed cleanup may have changed camera state. Reconcile rather than retrigger.</summary>
public sealed class AmbiguousOperationException(string message, Exception? inner = null) : CameraException(message,inner);
