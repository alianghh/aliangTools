using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AliangTools
{
    // 严格模式在 ALE 连接授权时拦截。关闭进程只是对已被拦截的连接作出响应。
    sealed class StrictFirewall : IDisposable
    {
        const uint FwpSubLayerNotFound = 0x80320007, FwpAlreadyExists = 0x80320009;
        const uint Persistent = 1, ClearActionRight = 8, Block = 0x1001;
        const int Equal = 0, NotEqual = 10, MatchSuffix = 11, UInt8 = 1, UInt16 = 2, UInt32 = 3, ByteBlob = 12;
        const int Loopback = 0x7f000001, Tcp = 6, ClassifyDrop = 3;
        static readonly Guid SubLayerKey = new Guid("89066cb9-2920-4133-9255-4d4a4088c2a0");
        static readonly Guid Connect4 = new Guid("c38d57d1-05a7-4c33-904f-7fbceee60e82");
        static readonly Guid Connect6 = new Guid("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
        static readonly Guid Accept4 = new Guid("e1cd9fe7-f4b5-4273-96c0-592e487b8650");
        static readonly Guid Accept6 = new Guid("a3b42c97-9f04-4672-b87e-cee9c483257f");
        static readonly Guid Bind4 = new Guid("1247d66d-0b60-4a15-8d44-7155d0f53a0c");
        static readonly Guid Bind6 = new Guid("55a650e1-5f0a-4eca-a653-88f53b26aa8c");
        static readonly Guid Application = new Guid("d78e1e87-8644-4ea5-9437-d809ecefc971");
        static readonly Guid RemoteAddress = new Guid("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
        static readonly Guid RemotePort = new Guid("c35a604d-d22b-4e1a-91b4-68f674ee674b");
        static readonly Guid LocalPort = new Guid("0c1ba1af-5765-453f-af22-a8f791ac775b");
        static readonly Guid IpProtocol = new Guid("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7");
        readonly IntPtr engine;
        readonly Guid subLayer;
        readonly uint flags;
        IntPtr subscription;
        NetEventCallback watcher;

        public StrictFirewall(bool temporary = false)
        {
            if (!Environment.Is64BitProcess) throw new InvalidOperationException("严格代理需要 64 位 Windows。");
            subLayer = temporary ? Guid.NewGuid() : SubLayerKey;
            flags = temporary ? 0 : Persistent;
            var session = new Session { Flags = temporary ? 1U : 0U, TxnWait = 5000 };
            Check(FwpmEngineOpen0(IntPtr.Zero, 10, IntPtr.Zero, ref session, out engine), "打开过滤引擎");
        }

        public void Replace(IDictionary<string, string> targets, int port, string relayPath)
        {
            List<Filter> previous = ReadOwnFilters();
            Check(FwpmTransactionBegin0(engine, 0), "开始过滤规则事务");
            bool committed = false;
            try
            {
                foreach (Filter old in previous)
                {
                    Guid key = old.Key;
                    Check(FwpmFilterDeleteByKey0(engine, ref key), "删除旧出站规则");
                }
                if (targets.Count == 0)
                {
                    Guid key = subLayer;
                    uint result = FwpmSubLayerDeleteByKey0(engine, ref key);
                    if (result != FwpSubLayerNotFound) Check(result, "移除严格代理过滤层");
                }
                else
                {
                    var layer = new SubLayer
                    {
                        Key = subLayer, Flags = flags, Weight = ushort.MaxValue,
                        Display = new Display { Name = "aliangTools 严格代理" }
                    };
                    uint result = FwpmSubLayerAdd0(engine, ref layer, IntPtr.Zero);
                    if (result != FwpAlreadyExists) Check(result, "创建严格代理过滤层");
                    foreach (KeyValuePair<string, string> target in targets)
                        AddTarget(target.Key, target.Value, port);
                    IntPtr resultBuffer;
                    Check(FwpmGetAppIdFromFileName0(relayPath, out resultBuffer), "取得专用内核的路径标识");
                    try
                    {
                        var otherApp = new Condition(Application, NotEqual, ByteBlob, resultBuffer);
                        var onlyPort = Number(LocalPort, Equal, UInt16, port);
                        Add("relay", Bind4, otherApp, onlyPort);
                        Add("relay", Bind6, onlyPort);
                    }
                    finally { FwpmFreeMemory0(ref resultBuffer); }
                }
                Check(FwpmTransactionCommit0(engine), "提交过滤规则");
                committed = true;
            }
            finally { if (!committed) FwpmTransactionAbort0(engine); }
        }

        void AddTarget(string path, string group, int port)
        {
            bool suffix = !Path.IsPathRooted(path);
            IntPtr appId = IntPtr.Zero, bytes = IntPtr.Zero;
            try
            {
                if (suffix)
                {
                    // WFP 的 FWP_MATCH_PREFIX 实际匹配路径尾部。
                    byte[] name = Encoding.Unicode.GetBytes("\\" + path.ToLowerInvariant() + "\0");
                    bytes = Marshal.AllocHGlobal(name.Length);
                    Marshal.Copy(name, 0, bytes, name.Length);
                    appId = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(Blob)));
                    Marshal.StructureToPtr(new Blob { Size = (uint)name.Length, Data = bytes }, appId, false);
                }
                else Check(FwpmGetAppIdFromFileName0(path, out appId), "取得 " + Path.GetFileName(path) + " 的路径标识");
                var app = new Condition(Application, suffix ? MatchSuffix : Equal, ByteBlob, appId);
                var notLoopback = Number(RemoteAddress, NotEqual, UInt32, Loopback);
                Add(group, Connect4, app, notLoopback);
                Add(group, Connect4, app, Number(RemotePort, NotEqual, UInt16, port));
                Add(group, Connect4, app, Number(IpProtocol, NotEqual, UInt8, Tcp));
                Add(group, Connect6, app);
                Add(group, Accept4, app, notLoopback);
                Add(group, Accept6, app);
            }
            finally
            {
                if (suffix)
                {
                    if (appId != IntPtr.Zero) Marshal.FreeHGlobal(appId);
                    if (bytes != IntPtr.Zero) Marshal.FreeHGlobal(bytes);
                }
                else if (appId != IntPtr.Zero) FwpmFreeMemory0(ref appId);
            }
        }

        static Condition Number(Guid field, int comparison, int type, int value)
        {
            return new Condition(field, comparison, type, new IntPtr(value));
        }

        void Add(string group, Guid layer, params Condition[] conditions)
        {
            int size = Marshal.SizeOf(typeof(Condition));
            IntPtr array = Marshal.AllocHGlobal(size * conditions.Length);
            try
            {
                for (int i = 0; i < conditions.Length; i++)
                    Marshal.StructureToPtr(conditions[i], IntPtr.Add(array, i * size), false);
                var filter = new Filter
                {
                    Display = new Display { Name = group },
                    Flags = flags | ClearActionRight, Layer = layer, SubLayer = subLayer,
                    Conditions = array, ConditionCount = (uint)conditions.Length,
                    Action = new FilterAction { Type = Block }
                };
                ulong id;
                Check(FwpmFilterAdd0(engine, ref filter, IntPtr.Zero, out id), "创建过滤规则");
            }
            finally { Marshal.FreeHGlobal(array); }
        }

        public void Listen(Action<string> blocked)
        {
            IntPtr setting;
            Check(FwpmEngineGetOption0(engine, 0, out setting), "读取 Windows 过滤事件状态");
            try
            {
                var value = (Value)Marshal.PtrToStructure(setting, typeof(Value));
                if (value.Data == IntPtr.Zero) throw new InvalidOperationException("Windows 过滤事件收集已关闭。");
            }
            finally { FwpmFreeMemory0(ref setting); }
            var groups = new Dictionary<ulong, string>();
            foreach (Filter filter in ReadOwnFilters())
                if (filter.Display.Name != "relay") groups[filter.Id] = filter.Display.Name;
            if (groups.Count == 0) throw new InvalidOperationException("未找到严格代理的网络过滤规则。");

            watcher = delegate(IntPtr context, IntPtr data)
            {
                try
                {
                    var evt = (NetEvent)Marshal.PtrToStructure(data, typeof(NetEvent));
                    if (evt.Type != ClassifyDrop || evt.Data == IntPtr.Zero) return;
                    string group;
                    if (groups.TryGetValue(unchecked((ulong)Marshal.ReadInt64(evt.Data)), out group)) blocked(group);
                }
                catch { }   // 不让异常穿过 Windows 的原生回调。
            };
            var options = new Subscription();
            Check(FwpmNetEventSubscribe1(engine, ref options, watcher, IntPtr.Zero, out subscription), "订阅连接拦截事件");
        }

        List<Filter> ReadOwnFilters()
        {
            var list = new List<Filter>();
            IntPtr enumeration;
            Check(FwpmFilterCreateEnumHandle0(engine, IntPtr.Zero, out enumeration), "枚举 Windows 过滤规则");
            try
            {
                uint count;
                do
                {
                    IntPtr entries;
                    Check(FwpmFilterEnum0(engine, enumeration, 128, out entries, out count), "读取 Windows 过滤规则");
                    try
                    {
                        for (int i = 0; i < count; i++)
                        {
                            var filter = (Filter)Marshal.PtrToStructure(Marshal.ReadIntPtr(entries, i * IntPtr.Size), typeof(Filter));
                            if (filter.SubLayer == subLayer) list.Add(filter);
                        }
                    }
                    finally { if (entries != IntPtr.Zero) FwpmFreeMemory0(ref entries); }
                } while (count == 128);
            }
            finally { FwpmFilterDestroyEnumHandle0(engine, enumeration); }
            return list;
        }

        static void Check(uint result, string operation)
        {
            if (result != 0)
                throw new InvalidOperationException(operation + "失败（Windows 错误码 0x" + result.ToString("X8") + "）。");
        }

        public void Dispose()
        {
            if (subscription != IntPtr.Zero) FwpmNetEventUnsubscribe0(engine, subscription);
            FwpmEngineClose0(engine);
            GC.KeepAlive(watcher);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Display { public string Name, Description; }

        [StructLayout(LayoutKind.Sequential)]
        struct Blob { public uint Size; public IntPtr Data; }

        [StructLayout(LayoutKind.Sequential)]
        struct Session
        {
            public Guid Key;
            public Display Display;
            public uint Flags, TxnWait, ProcessId;
            public IntPtr Sid, Username;
            public int KernelMode;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct SubLayer
        {
            public Guid Key;
            public Display Display;
            public uint Flags;
            public IntPtr ProviderKey;
            public Blob ProviderData;
            public ushort Weight;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Value
        {
            public int Type;
            public IntPtr Data;
            public Value(int type, IntPtr data) { Type = type; Data = data; }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Condition
        {
            public Guid Key;
            public int Match;
            public Value Value;
            public Condition(Guid key, int match, int type, IntPtr data)
            {
                Key = key; Match = match; Value = new Value(type, data);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct FilterAction { public uint Type; public Guid Key; }

        [StructLayout(LayoutKind.Explicit, Size = 16)]
        struct Context
        {
            [FieldOffset(0)] public ulong Raw;
            [FieldOffset(0)] public Guid Provider;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Filter
        {
            public Guid Key;
            public Display Display;
            public uint Flags;
            public IntPtr ProviderKey;
            public Blob ProviderData;
            public Guid Layer, SubLayer;
            public Value Weight;
            public uint ConditionCount;
            public IntPtr Conditions;
            public FilterAction Action;
            public Context Context;
            public IntPtr Reserved;
            public ulong Id;
            public Value EffectiveWeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct AddressUnion { public uint A, B, C, D; }

        [StructLayout(LayoutKind.Sequential)]
        struct EventHeader
        {
            public System.Runtime.InteropServices.ComTypes.FILETIME Time;
            public uint Flags, Version;
            public byte Protocol;
            public AddressUnion Local, Remote;
            public ushort LocalPort, RemotePort;
            public uint Scope;
            public Blob AppId;
            public IntPtr UserId;
            public int AddressFamily;
            public IntPtr PackageSid;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct NetEvent { public EventHeader Header; public int Type; public IntPtr Data; }

        [StructLayout(LayoutKind.Sequential)]
        struct Subscription { public IntPtr EnumTemplate; public uint Flags; public Guid SessionKey; }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        delegate void NetEventCallback(IntPtr context, IntPtr netEvent);

        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmEngineOpen0(IntPtr serverName, uint authnService, IntPtr authIdentity, ref Session session, out IntPtr engine);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmEngineClose0(IntPtr engine);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmEngineGetOption0(IntPtr engine, uint option, out IntPtr value);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmTransactionBegin0(IntPtr engine, uint flags);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmTransactionCommit0(IntPtr engine);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmTransactionAbort0(IntPtr engine);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmSubLayerAdd0(IntPtr engine, ref SubLayer layer, IntPtr securityDescriptor);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmSubLayerDeleteByKey0(IntPtr engine, ref Guid subLayerKey);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterAdd0(IntPtr engine, ref Filter filter, IntPtr securityDescriptor, out ulong id);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterDeleteByKey0(IntPtr engine, ref Guid filterKey);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterCreateEnumHandle0(IntPtr engine, IntPtr template, out IntPtr enumeration);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterEnum0(IntPtr engine, IntPtr enumeration, uint requested, out IntPtr entries, out uint count);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmFilterDestroyEnumHandle0(IntPtr engine, IntPtr enumeration);
        [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] static extern uint FwpmGetAppIdFromFileName0(string path, out IntPtr appId);
        [DllImport("fwpuclnt.dll")] static extern void FwpmFreeMemory0(ref IntPtr memory);
        [DllImport("fwpuclnt.dll")]
        static extern uint FwpmNetEventSubscribe1(IntPtr engine, ref Subscription subscription, NetEventCallback callback, IntPtr context, out IntPtr handle);
        [DllImport("fwpuclnt.dll")] static extern uint FwpmNetEventUnsubscribe0(IntPtr engine, IntPtr handle);
    }
}
