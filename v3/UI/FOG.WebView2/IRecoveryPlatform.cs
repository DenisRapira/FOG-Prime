using System.Threading;
using System.Threading.Tasks;

namespace FOG.WebView2;

internal interface IRecoveryPlatform
{
    Task<RecoverySnapshot> CaptureAsync(AdapterView adapter, CancellationToken token);
    Task<DnsObservation> ResolveAsync(bool youtube, CancellationToken token);
    Task ClearCacheAsync(RecoverySnapshot snapshot, CancellationToken token);
}
