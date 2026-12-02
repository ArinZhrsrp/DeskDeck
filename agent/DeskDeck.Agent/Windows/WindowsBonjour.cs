#if WINDOWS
using System.Runtime.InteropServices;

namespace DeskDeck.Agent;

/// <summary>
/// Windows: announces the Bonjour service through the system's DNS-SD API (dnsapi.dll, Windows 10 1809 and later), the
/// same responder Windows uses for its own mDNS. Unregistered on dispose.
/// </summary>
internal sealed class WindowsBonjour : IAnnouncement
{
    private const uint DnsQueryRequestVersion1 = 1;
    private const int DnsRequestPending = 9506;

    [StructLayout(LayoutKind.Sequential)]
    private struct DnsServiceRegisterRequest
    {
        public uint Version;
        public uint InterfaceIndex;
        public IntPtr pServiceInstance;
        public RegisterComplete pRegisterCompletionCallback;
        public IntPtr pQueryContext;
        public IntPtr hCredentials;
        [MarshalAs(UnmanagedType.Bool)] public bool unicastEnabled;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void RegisterComplete(uint status, IntPtr context, IntPtr instance);

    [DllImport("dnsapi.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr DnsServiceConstructInstance(string serviceName, string hostName, IntPtr ip4, IntPtr ip6, ushort port,
        ushort priority, ushort weight, uint propertiesCount, string[] keys, string[] values);
    [DllImport("dnsapi.dll")] private static extern uint DnsServiceRegister(ref DnsServiceRegisterRequest request, IntPtr cancel);
    [DllImport("dnsapi.dll")] private static extern uint DnsServiceDeRegister(ref DnsServiceRegisterRequest request, IntPtr cancel);
    [DllImport("dnsapi.dll")] private static extern void DnsServiceFreeInstance(IntPtr instance);

    // kept alive for as long as Windows may call it
    private static readonly RegisterComplete Callback = (_, _, instance) => { if (instance != IntPtr.Zero) DnsServiceFreeInstance(instance); };

    private DnsServiceRegisterRequest _request;
    private bool _registered;
    public bool Alive => _registered;

    public static WindowsBonjour? Register(string name, int port, IReadOnlyDictionary<string, string> txt)
    {
        try
        {
            var host = Environment.MachineName + ".local";
            var instance = DnsServiceConstructInstance($"{name}.{Bonjour.ServiceType}.local", host, IntPtr.Zero, IntPtr.Zero, (ushort)port, 0, 0,
                (uint)txt.Count, txt.Keys.ToArray(), txt.Values.ToArray());
            if (instance == IntPtr.Zero) return null;
            var b = new WindowsBonjour
            {
                _request = new DnsServiceRegisterRequest
                {
                    Version = DnsQueryRequestVersion1, InterfaceIndex = 0, pServiceInstance = instance,
                    pRegisterCompletionCallback = Callback, pQueryContext = IntPtr.Zero, hCredentials = IntPtr.Zero, unicastEnabled = false,
                },
            };
            var status = DnsServiceRegister(ref b._request, IntPtr.Zero);
            if (status != DnsRequestPending) { DnsServiceFreeInstance(instance); return null; }
            b._registered = true;
            return b;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; } // older Windows
    }

    public void Dispose()
    {
        if (!_registered) return;
        _registered = false;
        try { DnsServiceDeRegister(ref _request, IntPtr.Zero); } catch { }
    }
}
#endif
