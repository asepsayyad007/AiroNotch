using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace AiroSharePlay.Core;

/// <summary>
/// Independently monitors real OS internet reachability without relying on
/// AirDrop, Wi-Fi sharing state, or discovery services.
/// </summary>
public sealed class InternetConnectivityMonitor : IDisposable
{
    readonly CancellationTokenSource _cts = new();
    readonly SemaphoreSlim _probeLock = new(1, 1);
    readonly TimeSpan _pollInterval = TimeSpan.FromSeconds(5);

    volatile bool _hasInternet;
    Task? _loopTask;

    public bool HasInternet => _hasInternet;
    public event Action<bool>? StatusChanged;

    public void Start()
    {
        _hasInternet = HasAnyGatewayInterface();
        _loopTask ??= Task.Run(MonitorLoopAsync);
        TriggerProbe();
    }

    public void TriggerProbe()
    {
        if (_cts.IsCancellationRequested) return;
        _ = ProbeNowAsync();
    }

    async Task MonitorLoopAsync()
    {
        try
        {
            using var timer = new PeriodicTimer(_pollInterval);
            while (await timer.WaitForNextTickAsync(_cts.Token))
                await ProbeNowAsync();
        }
        catch (OperationCanceledException) { }
    }

    public async Task<bool> ProbeNowAsync()
    {
        if (_cts.IsCancellationRequested) return _hasInternet;
        if (!await _probeLock.WaitAsync(0)) return _hasInternet;
        try
        {
            bool next = await CheckReachabilityAsync(_cts.Token);
            if (next != _hasInternet)
            {
                _hasInternet = next;
                StatusChanged?.Invoke(next);
            }
            return next;
        }
        catch (OperationCanceledException)
        {
            return _hasInternet;
        }
        finally
        {
            _probeLock.Release();
        }
    }

    public static bool HasAnyGatewayInterface()
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable()) return false;
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var label = $"{ni.Name} {ni.Description}".ToLowerInvariant();
                if (label.Contains("awdl") || label.Contains("hyper-v") || label.Contains("vethernet") ||
                    label.Contains("vmware") || label.Contains("virtualbox") || label.Contains("wsl"))
                    continue;
                var props = ni.GetIPProperties();
                if (props.GatewayAddresses.Any(g => g.Address is { } a && !System.Net.IPAddress.Any.Equals(a)))
                    return true;
            }
        }
        catch { }
        return false;
    }

    static async Task<bool> CheckReachabilityAsync(CancellationToken ct)
    {
        if (!HasAnyGatewayInterface()) return false;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linked.CancelAfter(1200);
        var probes = new[]
        {
            TryTcpConnectAsync("1.1.1.1", 443, linked.Token),
            TryTcpConnectAsync("8.8.8.8", 53, linked.Token),
        };

        var remaining = probes.ToList();
        while (remaining.Count > 0)
        {
            var finished = await Task.WhenAny(remaining);
            remaining.Remove(finished);
            if (await finished)
            {
                linked.Cancel();
                return true;
            }
        }
        return false;
    }

    static async Task<bool> TryTcpConnectAsync(string host, int port, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            await tcp.ConnectAsync(host, port, ct);
            return tcp.Connected;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _cts.Dispose(); } catch { }
        try { _probeLock.Dispose(); } catch { }
    }
}
