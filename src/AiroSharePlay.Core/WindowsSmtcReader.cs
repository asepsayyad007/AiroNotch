using System.Runtime.InteropServices;

namespace AiroSharePlay.Core;

public sealed record SmtcMediaSession(
    string SourceAppId,
    string Title,
    string Artist,
    bool IsPlaying);

/// <summary>
/// Zero-dependency WinRT COM reader for Windows GlobalSystemMediaTransportControls (SMTC).
/// Reads the actual playing media title/artist from Chromium/Firefox/Spotify/etc.
/// regardless of which browser tab is currently active or focused.
/// </summary>
public static class WindowsSmtcReader
{
    static readonly Guid IidSessionManagerStatics = new("2050c4ee-11a0-57de-aed7-c97c70338245");
    static readonly Guid IidAsyncInfo = new("00000036-0000-0000-c000-000000000046");
    static readonly Guid IidAsyncOpManager = new("3eec115e-7346-5c27-8c5f-da78514a277b");
    static readonly Guid IidSessionManager = new("cace8eac-e86e-504a-ab31-5ff8ff1bce49");
    static readonly Guid IidSessionVectorView = new("9f6980d7-8dc2-39cf-875b-a8a36ddc242d");
    static readonly Guid IidSession = new("7148c835-9b14-5ae2-ab85-dc9b1c14e1a8");
    static readonly Guid IidAsyncOpMediaProps = new("b185e6f3-e0d8-51cb-913f-c98d48c93c46");
    static readonly Guid IidMediaProps = new("68856cf6-adb4-54b2-ac16-05837907acb6");
    static readonly Guid IidPlaybackInfo = new("94b4b6cf-e8ba-51ad-87a7-c10ade106127");

    const string ManagerClassId = "Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager";
    const int RpcEChangedMode = unchecked((int)0x80010106);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int RoInitialize(int initType);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern void RoUninitialize();

    [DllImport("combase.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int WindowsCreateString(string sourceString, int length, out IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

    [DllImport("combase.dll", PreserveSig = true)]
    static extern int RoGetActivationFactory(IntPtr activatableClassId, ref Guid iid, out IntPtr factory);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int ComOutPtr(IntPtr self, out IntPtr result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int ComOutInt(IntPtr self, out int result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int ComOutUInt(IntPtr self, out uint result);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int ComUIntOutPtr(IntPtr self, uint index, out IntPtr result);

    public static IReadOnlyList<SmtcMediaSession> ReadSessions()
    {
        var list = new List<SmtcMediaSession>();
        int initHr = RoInitialize(1 /*RO_INIT_MULTITHREADED*/);
        bool mustUninit = initHr is 0 or 1;
        if (!mustUninit && initHr != RpcEChangedMode)
            return list;

        IntPtr hClass = IntPtr.Zero;
        IntPtr factory = IntPtr.Zero;
        IntPtr opMgr = IntPtr.Zero;
        IntPtr mgr = IntPtr.Zero;
        try
        {
            if (WindowsCreateString(ManagerClassId, ManagerClassId.Length, out hClass) != 0 || hClass == IntPtr.Zero)
                return list;

            var iidStatics = IidSessionManagerStatics;
            if (RoGetActivationFactory(hClass, ref iidStatics, out factory) != 0 || factory == IntPtr.Zero)
                return list;

            var requestAsync = GetSlot<ComOutPtr>(factory, 6);
            if (requestAsync(factory, out opMgr) != 0 || opMgr == IntPtr.Zero)
                return list;

            if (!WaitAsyncCompleted(opMgr))
                return list;

            var iidOpMgr = IidAsyncOpManager;
            if (Marshal.QueryInterface(opMgr, ref iidOpMgr, out IntPtr opMgrTyped) != 0 || opMgrTyped == IntPtr.Zero)
                return list;
            try
            {
                if (GetSlot<ComOutPtr>(opMgrTyped, 8)(opMgrTyped, out mgr) != 0 || mgr == IntPtr.Zero)
                    return list;
            }
            finally
            {
                Marshal.Release(opMgrTyped);
            }

            var iidMgr = IidSessionManager;
            if (Marshal.QueryInterface(mgr, ref iidMgr, out IntPtr mgrTyped) != 0 || mgrTyped == IntPtr.Zero)
                return list;
            try
            {
                // Add CurrentSession first if any, then all sessions
                if (GetSlot<ComOutPtr>(mgrTyped, 6)(mgrTyped, out IntPtr curSession) == 0 && curSession != IntPtr.Zero)
                {
                    try
                    {
                        if (ReadSession(curSession) is { } cs)
                            list.Add(cs);
                    }
                    finally { Marshal.Release(curSession); }
                }

                if (GetSlot<ComOutPtr>(mgrTyped, 7)(mgrTyped, out IntPtr sessionsObj) == 0 && sessionsObj != IntPtr.Zero)
                {
                    try
                    {
                        var iidVec = IidSessionVectorView;
                        if (Marshal.QueryInterface(sessionsObj, ref iidVec, out IntPtr vec) == 0 && vec != IntPtr.Zero)
                        {
                            try
                            {
                                if (GetSlot<ComOutUInt>(vec, 7)(vec, out uint count) == 0)
                                {
                                    uint cap = Math.Min(count, 16);
                                    var getAt = GetSlot<ComUIntOutPtr>(vec, 6);
                                    for (uint i = 0; i < cap; i++)
                                    {
                                        if (getAt(vec, i, out IntPtr item) == 0 && item != IntPtr.Zero)
                                        {
                                            try
                                            {
                                                if (ReadSession(item) is { } s && !list.Any(x =>
                                                    string.Equals(x.SourceAppId, s.SourceAppId, StringComparison.OrdinalIgnoreCase) &&
                                                    string.Equals(x.Title, s.Title, StringComparison.Ordinal)))
                                                {
                                                    list.Add(s);
                                                }
                                            }
                                            finally { Marshal.Release(item); }
                                        }
                                    }
                                }
                            }
                            finally { Marshal.Release(vec); }
                        }
                    }
                    finally { Marshal.Release(sessionsObj); }
                }
            }
            finally
            {
                Marshal.Release(mgrTyped);
            }
        }
        catch
        {
            // Never let WinRT query errors disrupt caller
        }
        finally
        {
            if (mgr != IntPtr.Zero) Marshal.Release(mgr);
            if (opMgr != IntPtr.Zero) Marshal.Release(opMgr);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            if (hClass != IntPtr.Zero) WindowsDeleteString(hClass);
            if (mustUninit) RoUninitialize();
        }
        return list;
    }

    static SmtcMediaSession? ReadSession(IntPtr sessionObj)
    {
        var iidSess = IidSession;
        if (Marshal.QueryInterface(sessionObj, ref iidSess, out IntPtr sess) != 0 || sess == IntPtr.Zero)
            return null;
        try
        {
            string sourceApp = "";
            if (GetSlot<ComOutPtr>(sess, 6)(sess, out IntPtr hApp) == 0)
                sourceApp = ConsumeHString(hApp);

            bool isPlaying = false;
            if (GetSlot<ComOutPtr>(sess, 9)(sess, out IntPtr pbObj) == 0 && pbObj != IntPtr.Zero)
            {
                try
                {
                    var iidPb = IidPlaybackInfo;
                    if (Marshal.QueryInterface(pbObj, ref iidPb, out IntPtr pb) == 0 && pb != IntPtr.Zero)
                    {
                        try
                        {
                            if (GetSlot<ComOutInt>(pb, 7)(pb, out int pbStatus) == 0)
                                isPlaying = pbStatus == 4; // GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                        }
                        finally { Marshal.Release(pb); }
                    }
                }
                finally { Marshal.Release(pbObj); }
            }

            string title = "", artist = "";
            if (GetSlot<ComOutPtr>(sess, 7)(sess, out IntPtr opProps) == 0 && opProps != IntPtr.Zero)
            {
                try
                {
                    if (WaitAsyncCompleted(opProps))
                    {
                        var iidOpProps = IidAsyncOpMediaProps;
                        if (Marshal.QueryInterface(opProps, ref iidOpProps, out IntPtr opPropsTyped) == 0 && opPropsTyped != IntPtr.Zero)
                        {
                            try
                            {
                                if (GetSlot<ComOutPtr>(opPropsTyped, 8)(opPropsTyped, out IntPtr propsObj) == 0 && propsObj != IntPtr.Zero)
                                {
                                    try
                                    {
                                        var iidProps = IidMediaProps;
                                        if (Marshal.QueryInterface(propsObj, ref iidProps, out IntPtr props) == 0 && props != IntPtr.Zero)
                                        {
                                            try
                                            {
                                                if (GetSlot<ComOutPtr>(props, 6)(props, out IntPtr hTitle) == 0)
                                                    title = ConsumeHString(hTitle).Trim();
                                                if (GetSlot<ComOutPtr>(props, 9)(props, out IntPtr hArtist) == 0)
                                                    artist = ConsumeHString(hArtist).Trim();
                                            }
                                            finally { Marshal.Release(props); }
                                        }
                                    }
                                    finally { Marshal.Release(propsObj); }
                                }
                            }
                            finally { Marshal.Release(opPropsTyped); }
                        }
                    }
                }
                finally { Marshal.Release(opProps); }
            }

            if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(sourceApp))
                return null;
            return new SmtcMediaSession(sourceApp, title, artist, isPlaying);
        }
        finally
        {
            Marshal.Release(sess);
        }
    }

    static bool WaitAsyncCompleted(IntPtr asyncObj)
    {
        var iid = IidAsyncInfo;
        if (Marshal.QueryInterface(asyncObj, ref iid, out IntPtr asyncInfo) != 0 || asyncInfo == IntPtr.Zero)
            return false;
        try
        {
            var getStatus = GetSlot<ComOutInt>(asyncInfo, 7);
            for (int i = 0; i < 60; i++)
            {
                if (getStatus(asyncInfo, out int status) != 0)
                    return false;
                if (status == 1) return true; // Completed
                if (status is 2 or 3) return false; // Canceled / Error
                Thread.Sleep(5);
            }
            return false;
        }
        finally
        {
            Marshal.Release(asyncInfo);
        }
    }

    static string ConsumeHString(IntPtr hstr)
    {
        if (hstr == IntPtr.Zero) return "";
        try
        {
            IntPtr buf = WindowsGetStringRawBuffer(hstr, out uint len);
            return buf == IntPtr.Zero || len == 0 ? "" : Marshal.PtrToStringUni(buf, (int)len) ?? "";
        }
        finally
        {
            WindowsDeleteString(hstr);
        }
    }

    static T GetSlot<T>(IntPtr comPtr, int slot) where T : Delegate
    {
        IntPtr vtable = Marshal.ReadIntPtr(comPtr);
        IntPtr fnPtr = Marshal.ReadIntPtr(vtable, slot * IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fnPtr);
    }
}
