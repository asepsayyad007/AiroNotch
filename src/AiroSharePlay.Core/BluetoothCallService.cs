using System.Diagnostics;
using System.Runtime.InteropServices;
using AiroSharePlay.Core.Plugins;

namespace AiroSharePlay.Core;

/// <summary>
/// Manages direct mobile-to-PC Bluetooth Hands-Free (HFP) calls alongside call-capable plugins.
/// Detects active Hands-Free AG audio sessions and handles Answer, Decline/Hangup, Mute, and Dial actions.
/// </summary>
public sealed class BluetoothCallService
{
    readonly object _gate = new();
    PluginCallRecord? _currentCall;
    AppleAncsService? _ancs;
    ulong _activePhoneAddress;
    string _lastDialStatus = "";

    public event Action<PluginCallRecord?>? CallChanged;
    public Func<PluginCallRecord, bool>? CallFilterPredicate { get; set; }

    public string LastDialStatus
    {
        get { lock (_gate) return _lastDialStatus; }
    }

    public void SetActivePhoneAddress(ulong btAddress)
    {
        lock (_gate) _activePhoneAddress = btAddress;
    }

    public void AttachAncs(AppleAncsService ancs)
    {
        _ancs = ancs;
        ancs.CallStateChanged += UpdateFromPlugin;
    }

    public PluginCallRecord? CurrentCall
    {
        get { lock (_gate) return _currentCall; }
    }

    public void UpdateFromPlugin(PluginCallRecord record)
    {
        if (record.State != PluginCallState.Idle &&
            CallFilterPredicate is { } filter &&
            !filter(record))
            return;
        lock (_gate)
        {
            if (record.State == PluginCallState.Idle)
            {
                _currentCall = null;
            }
            else if (_currentCall is { } existing &&
                     string.Equals(existing.CallId, record.CallId, StringComparison.OrdinalIgnoreCase) &&
                     existing.State == record.State)
            {
                _currentCall = record with { StartedAtUtc = existing.StartedAtUtc };
            }
            else
            {
                _currentCall = record;
            }
        }
        CallChanged?.Invoke(CurrentCall);
    }

    public void ClearCall()
    {
        lock (_gate) _currentCall = null;
        CallChanged?.Invoke(null);
    }

    public bool ToggleMute(PluginHost? plugins = null)
    {
        PluginCallRecord? next;
        lock (_gate)
        {
            if (_currentCall is null) return false;
            next = _currentCall with { Muted = !_currentCall.Muted };
            _currentCall = next;
        }
        plugins?.SendCallCommand(next.PluginId, "call_mute", next.CallId, muted: next.Muted);
        CallChanged?.Invoke(next);
        return next.Muted;
    }

    public void Answer(PluginHost? plugins = null)
    {
        PluginCallRecord? next;
        lock (_gate)
        {
            if (_currentCall is null) return;
            next = _currentCall with { State = PluginCallState.Active, StartedAtUtc = DateTimeOffset.UtcNow };
            _currentCall = next;
        }
        if (string.Equals(next.PluginId, "apple-ancs", StringComparison.OrdinalIgnoreCase) && _ancs is not null)
        {
            _ = _ancs.PerformCurrentCallActionAsync(positive: true);
        }
        else if (plugins?.SendCallCommand(next.PluginId, "call_answer", next.CallId) != true)
        {
            if (_activePhoneAddress != 0) _ = BluetoothHfpClient.AnswerAsync(_activePhoneAddress);
            else SendHeadsetHookKey();
        }
        CallChanged?.Invoke(next);
    }

    public void Hangup(PluginHost? plugins = null)
    {
        PluginCallRecord? cur;
        lock (_gate)
        {
            cur = _currentCall;
            _currentCall = null;
        }
        if (cur is not null)
        {
            if (string.Equals(cur.PluginId, "apple-ancs", StringComparison.OrdinalIgnoreCase) && _ancs is not null)
            {
                _ = _ancs.PerformCurrentCallActionAsync(positive: false);
            }
            else if (plugins?.SendCallCommand(cur.PluginId, "call_hangup", cur.CallId) != true)
            {
                if (_activePhoneAddress != 0) _ = BluetoothHfpClient.HangupAsync(_activePhoneAddress);
                else { BluetoothHfpClient.CloseActiveSession(); SendHeadsetHookKey(); }
            }
        }
        else
        {
            BluetoothHfpClient.CloseActiveSession();
        }
        CallChanged?.Invoke(null);
    }

    public bool Dial(string rawNumber, PluginHost? plugins = null, string? deviceName = null, ulong btAddress = 0, string? contactName = null)
    {
        var clean = SanitizePhoneNumber(rawNumber);
        if (string.IsNullOrEmpty(clean))
        {
            lock (_gate) _lastDialStatus = "Enter a valid phone number or select a contact";
            CallChanged?.Invoke(CurrentCall);
            return false;
        }

        ulong targetAddr;
        lock (_gate) targetAddr = btAddress != 0 ? btAddress : _activePhoneAddress;

        var callId = $"dial-{Guid.NewGuid():N}"[..12];
        var displayName = string.IsNullOrWhiteSpace(contactName) ? clean : contactName.Trim();
        var rec = new PluginCallRecord(
            PluginId: "bluetooth-calls",
            CallId: callId,
            CallerName: displayName,
            PhoneNumber: clean,
            DeviceName: string.IsNullOrWhiteSpace(deviceName) ? "Bluetooth Phone" : deviceName,
            State: PluginCallState.Outgoing,
            Muted: false,
            StartedAtUtc: DateTimeOffset.UtcNow);

        lock (_gate)
        {
            _currentCall = rec;
            _lastDialStatus = $"Calling {displayName} over Bluetooth...";
        }
        CallChanged?.Invoke(rec);

        bool sentViaPlugin = plugins?.SendCallCommand("bluetooth-calls", "call_dial", callId, number: clean) == true;
        if (!sentViaPlugin)
        {
            _ = Task.Run(async () =>
            {
                var (ok, msg) = await BluetoothHfpClient.DialAsync(
                    targetAddr,
                    clean,
                    upd =>
                    {
                        bool changed = false;
                        lock (_gate)
                        {
                            if (_currentCall?.CallId != callId) return;
                            if (upd == HfpCallUpdateKind.Active && _currentCall.State != PluginCallState.Active)
                            {
                                _currentCall = _currentCall with { State = PluginCallState.Active, StartedAtUtc = DateTimeOffset.UtcNow };
                                _lastDialStatus = $"On call · {displayName}";
                                changed = true;
                            }
                            else if (upd == HfpCallUpdateKind.Ended)
                            {
                                _currentCall = null;
                                _lastDialStatus = $"Call ended · {displayName}";
                                changed = true;
                            }
                            else if (upd is HfpCallUpdateKind.InBandRingtoneMuted or HfpCallUpdateKind.InBandRingtoneActive)
                            {
                                bool silent = upd == HfpCallUpdateKind.InBandRingtoneMuted;
                                if (_currentCall.IsSilent != silent)
                                {
                                    _currentCall = _currentCall with { IsSilent = silent };
                                    changed = true;
                                }
                            }
                        }
                        if (changed) CallChanged?.Invoke(CurrentCall);
                    }).ConfigureAwait(false);
                lock (_gate)
                {
                    _lastDialStatus = msg;
                    if (!ok && _currentCall?.CallId == callId)
                        _currentCall = null;
                }
                CallChanged?.Invoke(CurrentCall);
            });
        }
        return true;
    }

    public static string SanitizePhoneNumber(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char ch in raw.Trim())
        {
            if (char.IsDigit(ch) || ch is '+' or '*' or '#')
                sb.Append(ch);
        }
        return sb.ToString();
    }

    [DllImport("user32.dll")]
    static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    static void SendHeadsetHookKey()
    {
        // VK_MEDIA_PLAY_PAUSE (0xB3) toggles HFP headset hook on paired Windows Bluetooth phones
        const byte vkPlayPause = 0xB3;
        const uint keyUp = 0x0002;
        try
        {
            keybd_event(vkPlayPause, 0, 0, UIntPtr.Zero);
            keybd_event(vkPlayPause, 0, keyUp, UIntPtr.Zero);
        }
        catch { }
    }
}
