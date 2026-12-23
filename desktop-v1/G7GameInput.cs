using G7Probe;
using Microsoft.Win32;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace G7Pro;

// Only entered after all XInput slots returned DEVICE_NOT_CONNECTED, in the G7
// 2.4G profile. Uses an installed official GameInput v3 runtime; never writes a driver.
internal enum GameInputEndpointResult { ProvenGamepad, MissingGamepad, UnprovenTopology, ProvenGeneric, GenericMappingUnavailable, GenericCaptureRequired }
internal sealed record GameInputEndpoint(ushort Vendor, ushort Product, uint Kinds, GameInputEndpointResult Result, GenericControllerLabels Labels = null);
internal sealed record GameInputProbeSummary(int Callbacks, int Connected, int MetadataRejected, GameInputEndpoint[] Endpoints, int Proven);

internal sealed unsafe partial class G7GameInput : IDisposable
{
    private const uint Gamepad = 0x00040000, Controller = 0x0000000E;
    private const uint Connected = 1, AsyncEnumeration = 1, Background = 0x40;

    // v3's Controller combines only controller axes, buttons, and switches.
    // This mask discovers candidates; generic reads require complete labeled physical proof.
    private const uint DiscoveryKinds = Gamepad | Controller;
    private static readonly Guid InterfaceId = new("20EFC1C7-5D9A-43BA-B26F-B807FA48609C");
    private static readonly object RuntimeLock = new();
    private static nint runtime;
    private nint input, device;
    private readonly GameInputGenericLayout generic;
    private readonly string captureSignature;
    internal bool NeedsCapture => generic?.NeedsCapture==true;
    internal bool NeedsAxisCapture => generic?.NeedsAxisCapture==true;
    internal ushort ReceiverProduct {get;}
    private long identityChecked=long.MinValue;
    private bool identityLost,hadCaptureReading;

    internal void RememberCapture(int[] codes,int neutral,GameInputGenericLayout.TriggerAxis? left=null,GameInputGenericLayout.TriggerAxis? right=null)
    {
        if(!NeedsCapture || captureSignature==null)
            throw new UserIssue("当前设备不需要按键识别。");
        G7CaptureStorage.Save(Diagnostics.Root,Fingerprint,captureSignature,codes,neutral,left,right);
    }
    private static GameInputGenericLayout CaptureFor(string fingerprint,string signature) =>
        G7CaptureStorage.Load(Diagnostics.Root,fingerprint,signature);
    internal string Fingerprint { get; }

    private G7GameInput(nint source, nint target, string fingerprint, GameInputGenericLayout generic,string captureSignature=null,ushort product=0x109C)
    {
        this.generic = generic; this.captureSignature=captureSignature;
        input = source;
        device = target;
        Fingerprint = fingerprint; ReceiverProduct=product;
    }

    internal static G7GameInput Open(CancellationToken cancel, Action<GameInputProbeSummary> observe = null, bool allowUnmapped=false,ushort product=0x109C)
    {
        cancel.ThrowIfCancellationRequested();
        if (!Environment.Is64BitProcess)
            throw new UserIssue("这版 G7 Pro GameInput 通道仅支持 Windows x64。");
        var inventory = DeviceTopology.PresentGameSirReceivers();
        if(product is not (0x1004 or 0x109C))throw new UserIssue("不支持此接收器的 GameInput 路线。");
        if(product==0x1004 && !NoLiveXInput())
            throw InputReport.Issue(InputFault.GameInputTopologyRejected,"未确认四个 XInput 插槽全部断开；不能改用 1004 GameInput。");
        if (!inventory.Contains(product))
        {
            if (inventory.Contains((ushort)0x6701))
                throw new UserIssue("当前只看到 G7 Pro 的 HID 模式，不能开启这条体感输入。");
            throw new XboxInputAbsent(); // retain the established path for other identities
        }
        nint api = CreateRuntime();
        if (api == 0)
            throw new UserIssue("Xbox 接口没有找到手柄；已装的 Microsoft GameInput 不支持所需的 v3 接口。未启动体感，也未输出。");
        try
        {
            G7Discovery.Match match = Discover(api, cancel, observe,product);
            G7GameInput target = null;
            try
            {
                ((delegate* unmanaged[Stdcall]<nint, uint, void>)Method(api, 16))(api, Background);
                // Re-read metadata on the acquired device; don't trust discovery-time buffers.
                DeviceInfo* info = null;
                if (((delegate* unmanaged[Stdcall]<nint, DeviceInfo**, int>)Method(match.Device,3))(match.Device,&info)<0 || info==null ||
                    !string.Equals(DeviceTopology.GameSirReceiver(Marshal.PtrToStringUTF8(info->Path),product),match.PhysicalRoot,StringComparison.OrdinalIgnoreCase))
                    throw InputReport.Issue(InputFault.GameInputTopologyRejected,"识别后接收器发生变化。");
                var labels=(info->Supported & Gamepad)==0 ? ReadGenericLabels(info):null;
                if(product==0x1004 && !Exact1004(info->Vendor,info->Product,info->Supported,info->UsagePage,info->UsageId,labels))
                    throw InputReport.Issue(InputFault.GameInputTopologyRejected,"1004 输入接口类型或元数据已变化。");
                var generic = product==0x109C && (info->Supported & Gamepad)==0 ? GameInputGenericLayout.Bind(labels) : null;
                string fingerprint=TargetIdentity.Fingerprint(match.PhysicalRoot);
                string signature=null;
                if(generic==null && (product==0x1004 || Exact109C(info->Vendor,info->Product,info->Supported,labels)))
                {
                    signature=CaptureSignature(info,product);
                    generic=CaptureFor(fingerprint,signature);
                    if(generic==null && allowUnmapped) generic=product==0x1004?GameInputGenericLayout.Probe1004(labels):GameInputGenericLayout.Probe109C(labels);
                }
                if ((info->Supported & Gamepad)==0 && generic==null)
                    throw InputReport.Issue(InputFault.GameInputGenericMapping,"未确认通用手柄的按键映射。请在连接设备中完成首次按键识别。");
                target = new G7GameInput(api, match.Device, fingerprint,generic,signature,product);
                api = 0; // the new session now owns both references
                for (int attempt = 0; attempt < 8; attempt++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (target.NeedsAxisCapture ? target.TryCaptureRaw(out _,out _,out _) :
                        target.TryRead(out var pad, requireCapturedNeutral:true) && (generic==null || (pad.Brake<=12 && pad.Throttle<=12)))
                    {
                        G7GameInput ready = target;
                        target = null;
                        return ready;
                    }
                    if (attempt < 7 && cancel.WaitHandle.WaitOne(150))
                        cancel.ThrowIfCancellationRequested();
                }
                if(generic!=null)throw InputReport.Issue(InputFault.GameInputNotReady,"通用手柄尚未回到已识别的中位。请松开所有按键和扳机；如仍不行，可在全局设置重新识别 G7 按键。");
                throw new UserIssue("找到了 G7 Pro 接收器，但 GameInput 尚未返回有效的按键和油刹。");
            }
            finally
            {
                if (target != null) target.Dispose();
                else if (api != 0) Marshal.Release(match.Device); // transfer never completed
            }
        }
        finally
        {
            if (api != 0) Marshal.Release(api);
        }
    }

    // Shared by live Open after the physical receiver check and by the
    // hardware-free CI reflection check. Never starts motion or output by itself.
    private static G7Discovery.Match Discover(nint api, CancellationToken cancel, Action<GameInputProbeSummary> observe,ushort product=0x109C)
    {
        using var discovery = new G7Discovery(Marshal.AddRef, Marshal.Release,product);
        int callbacks = 0, connectedCallbacks = 0, metadataRejected = 0, typeRejected = 0, topologyRejected = 0, provenMissingGamepad = 0, genericMappingRejected = 0;
        var endpoints = new HashSet<GameInputEndpoint>();
        DeviceCallback visit = (_, _, dev, _, current, _) =>
        {
            if (dev == 0) return;
            Interlocked.Increment(ref callbacks);
            if ((current & Connected) == 0)
            {
                discovery.Disconnected(dev);
                return;
            }
            Interlocked.Increment(ref connectedCallbacks);
            try
            {
                DeviceInfo* info = null;
                if (((delegate* unmanaged[Stdcall]<nint, DeviceInfo**, int>)Method(dev, 3))(dev, &info) < 0 ||
                    info == null)
                {
                    Interlocked.Increment(ref metadataRejected);
                    return;
                }
                // Endpoint identity is not the receiver identity. Resolve the official
                // GameInput PnP path to its real 109C ancestor before allowing any input.
                string candidate = DeviceTopology.GameSirReceiver(Marshal.PtrToStringUTF8(info->Path),product);
                var result = ClassifyEndpoint(info->Supported, candidate,receiverProduct:product);
                GenericControllerLabels labels = null;
                if(result==GameInputEndpointResult.MissingGamepad && (info->Supported & 6)==6)
                {
                    labels=ReadGenericLabels(info);
                    result=ClassifyEndpoint(info->Supported,candidate,labels,true,product);
                    bool exact=product==0x1004?Exact1004(info->Vendor,info->Product,info->Supported,info->UsagePage,info->UsageId,labels)
                        :Exact109C(info->Vendor,info->Product,info->Supported,labels);
                    if(result==GameInputEndpointResult.GenericMappingUnavailable && exact)
                        result=CaptureFor(TargetIdentity.Fingerprint(candidate),CaptureSignature(info,product))!=null?GameInputEndpointResult.ProvenGeneric:GameInputEndpointResult.GenericCaptureRequired;
                }
                lock (endpoints)
                    if (endpoints.Count < 16) endpoints.Add(new(info->Vendor, info->Product, info->Supported, result,labels));
                if (result == GameInputEndpointResult.UnprovenTopology)
                {
                    Interlocked.Increment(ref topologyRejected);
                    return;
                }
                if (result == GameInputEndpointResult.GenericMappingUnavailable)
                {
                    Interlocked.Increment(ref genericMappingRejected);
                    return;
                }
                if (result == GameInputEndpointResult.MissingGamepad)
                {
                    Interlocked.Increment(ref typeRejected);
                    Interlocked.Increment(ref provenMissingGamepad);
                    return;
                }
                discovery.Connected(dev, candidate);
            }
            catch (Exception) { discovery.Fault(); }
        };
        try
        {
            ObserveCallbacks(api, visit, cancel);
        }
        finally
        {
            lock (endpoints)
                observe?.Invoke(new(callbacks, connectedCallbacks, metadataRejected,
                    endpoints.OrderBy(e => e.Vendor).ThenBy(e => e.Product).ThenBy(e => e.Kinds).ThenBy(e => e.Result).ToArray(), discovery.Count));
            Diagnostics.Write($"G7 GameInput discovery: callbacks={callbacks} connected_callbacks={connectedCallbacks} metadata_rejected={metadataRejected} type_rejected={typeRejected} topology_rejected={topologyRejected} generic_mapping_rejected={genericMappingRejected} distinct_proven={discovery.Count}");
        }
        return discovery.Take(cancel, () => NoDiscoveryMatch(connectedCallbacks, topologyRejected, provenMissingGamepad,genericMappingRejected));
    }

    // The structured report carries only a fixed diagnosis, never the path or
    // identity, and old versions/CI logs retain the original localized error.
    private static UserIssue NoDiscoveryMatch(int connected, int topologyRejected, int provenMissingGamepad, int genericMappingRejected=0) =>
        InputReport.Issue(connected == 0 ? InputFault.GameInputNoConnectedCallback :
            genericMappingRejected != 0 ? InputFault.GameInputGenericMapping :
            provenMissingGamepad != 0 ? InputFault.GameInputMissingGamepad :
            topologyRejected != 0 ? InputFault.GameInputTopologyRejected : InputFault.GameInputNoMatch,
            "Xbox 接口没有找到手柄，GameInput 也没有找到可与体感配对的 G7 Pro 2.4G 接收器。");

    private static string CaptureSignature(DeviceInfo* info,ushort product=0x109C) =>
        G7CaptureStorage.MakeSignature(info->Revision,info->UsagePage,info->UsageId,
            TargetIdentity.Fingerprint(Marshal.PtrToStringUTF8(info->Path)),product);

    private static bool Exact109C(ushort vendor,ushort product,uint kinds,GenericControllerLabels labels) =>
        vendor==0x045E && product==0x02FF && kinds==0xF && GameInputGenericLayout.ExactUnlabelled(labels);

    private static bool Exact1004(ushort vendor,ushort product,uint kinds,ushort usagePage,ushort usageId,GenericControllerLabels labels) =>
        vendor==0x045E && product==0x02FF && kinds==0xF && usagePage==1 && usageId==5 && GameInputGenericLayout.ExactUnlabelled(labels);

    private static GameInputEndpointResult ClassifyEndpoint(uint supported, string physicalRoot,
        GenericControllerLabels labels=null, bool genericInspected=false,ushort receiverProduct=0x109C)
    {
        if(receiverProduct is not (0x1004 or 0x109C) || !TargetIdentity.OwnPhysicalDevice(physicalRoot,receiverProduct))return GameInputEndpointResult.UnprovenTopology;
        // 1004 only has one newly proven candidate shape. No Gamepad or
        // labeled-layout inference is added under this legacy shared PID.
        if(receiverProduct==0x1004)
            return genericInspected?GameInputEndpointResult.GenericMappingUnavailable:GameInputEndpointResult.MissingGamepad;
        if((supported & Gamepad)!=0)return GameInputEndpointResult.ProvenGamepad;
        if((supported & 6)==6 && genericInspected)
            return GameInputGenericLayout.Bind(labels)!=null ? GameInputEndpointResult.ProvenGeneric : GameInputEndpointResult.GenericMappingUnavailable;
        return GameInputEndpointResult.MissingGamepad;
    }

    internal static bool VerifyGenericEvidence()
    {
        const string receiver=@"USB\VID_3537&PID_109C\fixture";
        var labels=new GenericControllerLabels([19,16],
            [7,8,9,10,15,18,5,4,17,20,11,12,13,14],[]);
        // Reconstruct the reported 045E:02FF 0xF with hypothetical valid
        // label evidence. An unrelated 0000 endpoint can NEVER qualify.
        var actual=new GenericControllerLabels(new int[6],new int[16],[new(-1,new int[8])]);
        const string receiver1004=@"USB\VID_3537&PID_1004\fixture";
        return Exact1004(0x045E,0x02FF,0xF,1,5,actual) &&
            !Exact1004(0,0,0xF,1,4,actual) && !Exact1004(0x045E,0x02FF,0xF,1,4,actual) &&
            !Exact1004(0x045E,0x02FF,0xE,1,5,actual) &&
            !Exact1004(0x045E,0x02FF,0xF,1,5,actual with{Axes=new int[3]}) &&
            ClassifyEndpoint(0xF,receiver1004,actual,true,0x1004)==GameInputEndpointResult.GenericMappingUnavailable &&
            ClassifyEndpoint(0xF,@"BTHENUM\VID_3537&PID_1022\fixture",actual,true,0x1004)==GameInputEndpointResult.UnprovenTopology &&
            ClassifyEndpoint(0xF,@"ROOT\VJOY\fixture",actual,true,0x1004)==GameInputEndpointResult.UnprovenTopology &&
            ClassifyEndpoint(0xF,receiver,actual,true,0x1004)==GameInputEndpointResult.UnprovenTopology &&
            Exact109C(0x045E,0x02FF,0xF,actual) &&
            !Exact109C(0,0,0xF,actual) && !Exact109C(0x045E,0x02FF,0xE,actual) &&
            !Exact109C(0x045E,0x02FF,0xF,actual with{Buttons=new int[15]}) &&
            ClassifyEndpoint(0xF,receiver,labels,true)==GameInputEndpointResult.ProvenGeneric &&
            ClassifyEndpoint(0xF,null,labels,true)==GameInputEndpointResult.UnprovenTopology &&
            ClassifyEndpoint(0xF,@"USB\VID_3537&PID_1004\fixture",labels,true)==GameInputEndpointResult.UnprovenTopology &&
            ClassifyEndpoint(0xF,receiver,null,true)==GameInputEndpointResult.GenericMappingUnavailable &&
            ClassifyEndpoint(0xF,receiver,labels with{Axes=[16,-1]},true)==GameInputEndpointResult.GenericMappingUnavailable &&
            ClassifyEndpoint(4,receiver,labels,true)==GameInputEndpointResult.MissingGamepad &&
            ClassifyEndpoint(Gamepad,receiver,null,true)==GameInputEndpointResult.ProvenGamepad;
    }

    private static void ObserveCallbacks(nint api, DeviceCallback visit, CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        ObserveCallbacks(api, visit, cancel,
            Marshal.GetDelegateForFunctionPointer<RegisterDeviceCallback>(Method(api, 8)),
            Marshal.GetDelegateForFunctionPointer<UnregisterCallback>(Method(api, 12)));
    }

    private static void ObserveCallbacks(nint api, DeviceCallback visit, CancellationToken cancel,
        RegisterDeviceCallback register, UnregisterCallback unregister, Action<CancellationToken> fixtureWait = null)
    {
        cancel.ThrowIfCancellationRequested();
        ulong callbackToken = 0;
        try
        {
            int hr = register(api, 0, DiscoveryKinds, Connected, AsyncEnumeration, 0, visit, out callbackToken);
            if (hr < 0 || callbackToken == 0)
            {
                Diagnostics.Write($"G7 GameInput registration failed: HRESULT=0x{hr:X8} valid_token={callbackToken != 0}");
                throw new UserIssue("GameInput 没能核对手柄或它的物理连接。没有输出。");
            }
            // BlockingEnumeration can return zero while GameInput is still discovering PnP nodes.
            // Keep the subscription alive for a complete observation window, never choose the first arrival.
            G7Discovery.ObserveWindow(cancel, fixtureWait);
        }
        finally
        {
            try
            {
                // Always called from the owning worker, never from a GameInput callback.
                // v3 drains any active invocation before this method returns.
                if (callbackToken != 0 && unregister(api, callbackToken) == 0)
                {
                    Diagnostics.Write("G7 GameInput callback unregister did not find a registration");
                    throw new UserIssue("GameInput 没能核对手柄或它的物理连接。没有输出。");
                }
            }
            finally { GC.KeepAlive(visit); }
        }
    }

    // Exact shipped verifier: exercise the real registration/filter/cleanup
    // without an installed device or any fixture hook in the live entry point.
    internal static bool VerifyDiscoveryKinds()
    {
        const uint fixtureControllerAxis = 0x2; // SDK: GameInputKindControllerAxis
        const ushort vendor = 0x3537, pid = 0x109C;
        const string verifiedParent = @"USB\VID_3537&PID_109C\fixture";
        const string rejectedParent = @"USB\VID_3537&PID_6701\fixture";

        bool Exercise(ushort advertisedPid, uint advertisedCapability, string physicalProof, InputFault expected, ushort advertisedVendor = vendor)
        {
            bool subscribed = false, unsubscribed = false, callbackAfterRegistration = false;
            DeviceCallback callback = null;
            uint kinds = 0;
            int references = 0, connectedCallbacks = 0, topologyRejected = 0, missingGamepad = 0;
            using var discovery = new G7Discovery(_ => ++references, _ => --references);
            int Register(nint api, nint filter, uint kind, uint status, uint initialEnumeration, nint context,
                DeviceCallback notify, out ulong token)
            {
                subscribed = filter == 0 && status == Connected && initialEnumeration == AsyncEnumeration;
                kinds = kind;
                callback = notify;
                token = 1;
                return 0;
            }
            byte Unregister(nint api, ulong token)
            {
                unsubscribed = token == 1;
                callback = null;
                return (byte)(unsubscribed ? 1 : 0);
            }

            ObserveCallbacks(0, (_, _, handle, _, current, _) =>
            {
                callbackAfterRegistration = subscribed && !unsubscribed;
                if (handle == 0 || (current & Connected) == 0) return;
                connectedCallbacks++;
                var endpoint = new GameInputEndpoint(advertisedVendor, advertisedPid, advertisedCapability,
                    ClassifyEndpoint(advertisedCapability, physicalProof));
                if (endpoint.Result == GameInputEndpointResult.UnprovenTopology) topologyRejected++;
                else if (endpoint.Result == GameInputEndpointResult.MissingGamepad) missingGamepad++;
                else discovery.Connected(handle, physicalProof);
            }, default, Register, Unregister, _ =>
            {
                // GameInput's documented discovery filter intersects the device's supported kinds.
                if ((kinds & advertisedCapability) != 0) callback(1, 0, 42, 0, Connected, 0);
            });

            if (!subscribed || !unsubscribed || callbackAfterRegistration != (advertisedCapability != 0) ||
                kinds != (0x00040000u | 0x0000000Eu)) return false;
            try
            {
                var selected = discovery.Take(default, () => NoDiscoveryMatch(connectedCallbacks, topologyRejected, missingGamepad));
                --references; // the returned reference is now caller-owned
                return expected == InputFault.None && selected.Device == 42 && selected.PhysicalRoot == verifiedParent && references == 0;
            }
            catch (UserIssue exception)
            {
                return expected != InputFault.None &&
                    InputReport.Classify(exception, InputPhase.ChannelBinding) == expected && references == 0;
            }
        }

        // Replay a two-callback enumeration such as the reported regression:
        // match an aliased 109C endpoint while ignoring an unrelated endpoint.
        // Distinct same-root Gamepad endpoints remain ambiguous, even if IDs agree.
        bool TwoCandidates(string secondRoot, uint secondKinds, bool sameHandle, bool expectAmbiguous)
        {
            int references = 0;
            using (var discovery = new G7Discovery(_ => ++references, _ => --references))
            {
                void Visit(nint handle, uint supported, string physicalRoot)
                {
                    if (ClassifyEndpoint(supported,physicalRoot) == GameInputEndpointResult.ProvenGamepad)
                        discovery.Connected(handle,physicalRoot);
                }
                Visit(42, Gamepad, verifiedParent);
                Visit(sameHandle ? 42 : 43, secondKinds, secondRoot);
                try
                {
                    var result = discovery.Take(default);
                    references--;
                    if (expectAmbiguous || result.Device != 42 || result.PhysicalRoot != verifiedParent) return false;
                }
                catch (UserIssue issue)
                {
                    if (!expectAmbiguous || InputReport.Classify(issue,InputPhase.ChannelBinding) != InputFault.GameInputAmbiguous)
                        return false;
                }
            }
            return references == 0;
        }

        return GameInputGenericLayout.Verify() && G7CaptureStorage.Verify() && VerifyGenericEvidence() && TwoCandidates(null, Gamepad, false, false) &&
            TwoCandidates(verifiedParent, fixtureControllerAxis, false, false) &&
            TwoCandidates(verifiedParent, Gamepad, true, false) &&
            TwoCandidates(verifiedParent, Gamepad, false, true) &&
            TwoCandidates(@"USB\VID_3537&PID_109C\other", Gamepad, false, true) &&
            Exercise(pid, Gamepad | fixtureControllerAxis, verifiedParent, InputFault.None) &&
            Exercise(pid, 0, null, InputFault.GameInputNoConnectedCallback) &&
            Exercise(pid, Gamepad, null, InputFault.GameInputTopologyRejected) &&
            Exercise(pid, fixtureControllerAxis, verifiedParent, InputFault.GameInputMissingGamepad) &&
            Exercise(pid, Gamepad, rejectedParent, InputFault.GameInputTopologyRejected) &&
            Exercise(0x6701, Gamepad, rejectedParent, InputFault.GameInputTopologyRejected) &&
            Exercise(0x1004, Gamepad, @"USB\VID_3537&PID_1004\fixture", InputFault.GameInputTopologyRejected) &&
            Exercise(0x02FF, Gamepad, verifiedParent, InputFault.None, advertisedVendor:0x045E) &&
            Exercise(0x02FF, Gamepad, null, InputFault.GameInputTopologyRejected, advertisedVendor:0x045E) &&
            Exercise(0x02FF, fixtureControllerAxis, verifiedParent, InputFault.GameInputMissingGamepad, advertisedVendor:0x045E);
    }

    private static bool NoLiveXInput()
    {
        try { return Enumerable.Range(0,4).All(i=>!Pad.ReadSlot((uint)i).HasValue); }
        catch(UserIssue){return false;}
    }

    // The acquired COM device is never replaced in this session. A lost
    // endpoint, changed physical root, different signature, or newly available
    // XInput route permanently ends the new fallback session.
    private bool StillSelected()
    {
        if(identityLost||device==0)return false;
        if(ReceiverProduct!=0x1004)return true;
        long now=Environment.TickCount64;
        if(identityChecked!=long.MinValue&&now-identityChecked<500)return true;
        identityChecked=now;
        try
        {
            var ticket=new HomeInputTicket(HomeInputKind.G7,Fingerprint,ReceiverProduct);
            DeviceInfo* info=null;
            if(HomeInputScan.Read(default,gameInput:false).Matches(ticket,forProbe:false) &&
                ((delegate* unmanaged[Stdcall]<nint,DeviceInfo**,int>)Method(device,3))(device,&info)>=0&&info!=null &&
                Exact1004(info->Vendor,info->Product,info->Supported,info->UsagePage,info->UsageId,ReadGenericLabels(info)) &&
                CaptureSignature(info,ReceiverProduct)==captureSignature &&
                DeviceTopology.GameSirReceiver(Marshal.PtrToStringUTF8(info->Path),ReceiverProduct) is string root &&
                TargetIdentity.Fingerprint(root)==Fingerprint)return true;
        }
        catch(Exception){}
        identityLost=true; return false;
    }

    internal bool TryRead(out Pad pad,bool requireCapturedNeutral=false)
    {
        pad = default;
        if (!StillSelected() || (((delegate* unmanaged[Stdcall]<nint, uint>)Method(device, 5))(device) & Connected) == 0)
        { if(ReceiverProduct==0x1004)identityLost=true; return false; }
        nint reading = 0;
        if (((delegate* unmanaged[Stdcall]<nint, uint, nint, nint*, int>)Method(input, 4))(input, generic==null ? Gamepad : Controller, device, &reading) < 0 ||
            reading == 0) return false;
        try
        {
            if(generic!=null)return ReadGeneric(reading,out pad,requireCapturedNeutral);
            GamepadState state = default;
            if (((delegate* unmanaged[Stdcall]<nint, GamepadState*, byte>)Method(reading, 18))(reading, &state) == 0)
                return false;
            return Decode(state.Buttons, state.LeftTrigger, state.RightTrigger, out pad);
        }
        finally { Marshal.Release(reading); }
    }

    internal bool TryCaptureRaw(out float[] axes,out byte[] buttons,out int state)
    {
        axes=null;buttons=null;state=-1;
        if(!NeedsCapture||!StillSelected()||(((delegate* unmanaged[Stdcall]<nint,uint>)Method(device,5))(device)&Connected)==0)
        {if(ReceiverProduct==0x1004)identityLost=true;return false;}
        nint reading=0;
        if(((delegate* unmanaged[Stdcall]<nint,uint,nint,nint*,int>)Method(input,4))(input,Controller,device,&reading)<0||reading==0)
        {if(ReceiverProduct==0x1004&&hadCaptureReading)identityLost=true;return false;}
        try
        {
            float[] a=new float[6];byte[] b=new byte[16];int[] c=new int[1];
            if(!ReadGenericArrays(reading,a,b,c)||!GameInputGenericLayout.ValidAxes(a)||b.Any(x=>x>1)||c[0] is <0 or >8)return false;
            axes=a;buttons=b;state=c[0];hadCaptureReading=true;return true;
        }
        finally{Marshal.Release(reading);}
    }
    internal bool TryCaptureSample(out byte[] buttons,out int state)
    {
        if(!TryCaptureRaw(out var axes,out buttons,out state)||axes[4] is <0 or >.05f||axes[5] is <0 or >.05f)
        {buttons=null;state=-1;return false;}
        return true;
    }

    private bool ReadGeneric(nint reading, out Pad pad,bool requireCapturedNeutral)
    {
        pad=default;
        Span<float> av=stackalloc float[generic.AxisCount];
        Span<byte> bv=stackalloc byte[generic.ButtonCount];
        Span<int> sv=stackalloc int[generic.SwitchCount];
        return ReadGenericArrays(reading,av,bv,sv)&&generic.Read(av,bv,sv,out pad,requireCapturedNeutral);
    }
    private bool ReadGenericArrays(nint reading,Span<float> av,Span<byte> bv,Span<int> sv)
    {
        uint axes=((delegate* unmanaged[Stdcall]<nint,uint>)Method(reading,6))(reading);
        uint buttons=((delegate* unmanaged[Stdcall]<nint,uint>)Method(reading,8))(reading);
        uint switches=((delegate* unmanaged[Stdcall]<nint,uint>)Method(reading,10))(reading);
        if(axes!=av.Length||buttons!=bv.Length||switches!=sv.Length)return false;
        fixed(float* a=av) fixed(byte* b=bv) fixed(int* c=sv)
        {
            return ((delegate* unmanaged[Stdcall]<nint,uint,float*,uint>)Method(reading,7))(reading,axes,a)==axes &&
                ((delegate* unmanaged[Stdcall]<nint,uint,byte*,uint>)Method(reading,9))(reading,buttons,b)==buttons &&
                (switches==0 || ((delegate* unmanaged[Stdcall]<nint,uint,int*,uint>)Method(reading,11))(reading,switches,c)==switches);
        }
    }

    private static GenericControllerLabels ReadGenericLabels(DeviceInfo* info)
    {
        var c=info->ControllerInfo;
        if(c==null || c->AxisCount>64 || c->ButtonCount>128 || c->SwitchCount>16)return null;
        var axis=c->AxisLabels==null ? Enumerable.Repeat(-1,(int)c->AxisCount).ToArray() :
            new ReadOnlySpan<int>(c->AxisLabels,(int)c->AxisCount).ToArray();
        var buttons=c->ButtonLabels==null ? Enumerable.Repeat(-1,(int)c->ButtonCount).ToArray() :
            new ReadOnlySpan<int>(c->ButtonLabels,(int)c->ButtonCount).ToArray();
        var switches=new GenericSwitchLabels[c->SwitchCount];
        for(int i=0;i<switches.Length;i++)
        {
            if(c->SwitchInfo==null){switches[i]=new(-1,Enumerable.Repeat(-1,8).ToArray());continue;}
            var sw=c->SwitchInfo+i;
            switches[i]=new(sw->Kind,new ReadOnlySpan<int>(sw->Labels,8).ToArray());
        }
        return new(axis,buttons,switches);
    }

    // Output assignments remain exactly the same as the shared XInput Pad layout.
    private static readonly uint[] OutputBits =
        [4, 8, 0x10, 0x20, 0x400, 0x800, 2, 1, 0x1000, 0x2000, 0x40, 0x80, 0x100, 0x200];

    internal static bool Decode(uint flags, float left, float right, out Pad pad)
    {
        pad = default;
        if (!float.IsFinite(left) || !float.IsFinite(right) || left is < 0 or > 1 || right is < 0 or > 1)
            return false;
        pad.Throttle = (byte)MathF.Round(right * 255);
        pad.Brake = (byte)MathF.Round(left * 255);
        for (int index = 0; index < OutputBits.Length; index++)
            if ((flags & OutputBits[index]) != 0) pad.Buttons |= 1u << index;
        return true;
    }

    public void Dispose()
    {
        if (device != 0) { Marshal.Release(device); device = 0; }
        if (input != 0) { Marshal.Release(input); input = 0; }
    }

    internal static bool ExpectedX64Layout() => !Environment.Is64BitProcess ||
        (Marshal.OffsetOf<DeviceInfo>(nameof(DeviceInfo.Path)).ToInt32() == 136 &&
         Marshal.OffsetOf<DeviceInfo>(nameof(DeviceInfo.ControllerInfo)).ToInt32() == 168 &&
         Marshal.OffsetOf<ControllerInfo>(nameof(ControllerInfo.AxisLabels)).ToInt32() == 8 &&
         Marshal.OffsetOf<ControllerInfo>(nameof(ControllerInfo.ButtonLabels)).ToInt32() == 24 &&
         Marshal.OffsetOf<ControllerInfo>(nameof(ControllerInfo.SwitchInfo)).ToInt32() == 40 &&
         sizeof(SwitchInfo) == 36 &&
         Marshal.SizeOf<GamepadState>() == 28);

    private static nint CreateRuntime()
    {
        lock (RuntimeLock)
        {
            if (runtime != 0) return Initialize(runtime);
            // Microsoft documents System32 and the machine-wide 32-bit-registry
            // RedistDir. Do not probe the current/extracted/working folder.
            var paths = new List<string> { Path.Combine(Environment.SystemDirectory, "GameInputRedist.dll"),
                Path.Combine(Environment.SystemDirectory, "GameInput.dll") };
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            using var registry = machine.OpenSubKey(@"SOFTWARE\Microsoft\GameInput");
            if (registry?.GetValue("RedistDir", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string dir &&
                Path.IsPathFullyQualified(dir) && !dir.StartsWith(@"\\", StringComparison.Ordinal))
            {
                string canonical = Path.GetFullPath(dir);
                string[] allowed = [Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)];
                if (allowed.Any(parent => parent.Length != 0 &&
                    canonical.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase)))
                    paths.Insert(1, Path.Combine(canonical, "GameInputRedist.dll"));
            }
            foreach (string path in paths)
            {
                nint module = LoadLibraryExW(path, 0, 0x900); // DLL directory and System32 only
                if (module == 0) continue;
                nint source = Initialize(module);
                if (source != 0) { runtime = module; return source; }
                FreeLibrary(module);
            }
            return 0;
        }
    }

    private static nint Initialize(nint module)
    {
        if (!NativeLibrary.TryGetExport(module, "GameInputInitialize", out nint entry)) return 0;
        Guid iid = InterfaceId;
        nint result = 0;
        return ((delegate* unmanaged[Stdcall]<Guid*, nint*, int>)entry)(&iid, &result) < 0 ? 0 : result;
    }

    private static nint Method(nint receiver, int index) => ((nint**)receiver)[0][index];

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void DeviceCallback(ulong token, nint context, nint device, ulong timestamp, uint current, uint previous);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int RegisterDeviceCallback(nint api, nint device, uint inputKind, uint statusFilter,
        uint enumerationKind, nint context, DeviceCallback visit, out ulong token);

    // Windows x64 C++ bool is a byte, not an HRESULT or Win32 BOOL.
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate byte UnregisterCallback(nint api, ulong token);

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfo
    {
        internal ushort Vendor, Product, Revision, UsagePage, UsageId;
        private fixed ushort Versions[8];
        private fixed byte AppLocalIds[64];
        private uint Family;
        internal uint Supported;
        private uint Motors, SystemButtons;
        private Guid ContainerId;
        private nint DisplayName;
        internal nint Path;
        private nint KeyboardInfo, MouseInfo, SensorsInfo;
        internal ControllerInfo* ControllerInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ControllerInfo
    {
        internal uint AxisCount;
        internal int* AxisLabels;
        internal uint ButtonCount;
        internal int* ButtonLabels;
        internal uint SwitchCount;
        internal SwitchInfo* SwitchInfo;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct SwitchInfo
    {
        internal fixed int Labels[8];
        internal int Kind;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GamepadState
    {
        internal uint Buttons;
        internal float LeftTrigger, RightTrigger, LX, LY, RX, RY;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint LoadLibraryExW(string name, nint file, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool FreeLibrary(nint module);

    private static class DeviceTopology
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct InterfaceData { internal uint Size; internal Guid Class; internal uint Flags; internal nint Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        private struct DevInfo { internal uint Size; internal Guid Class; internal uint Node; internal nint Reserved; }

        internal static HashSet<ushort> PresentGameSirReceivers()
        {
            const uint filter = 0x101; // CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT
            if (CM_Get_Device_ID_List_SizeW(out uint chars, "USB", filter) != 0 || chars is < 2 or > 262144)
                return [];
            char[] ids = new char[chars];
            fixed (char* data = ids)
                if (CM_Get_Device_ID_ListW("USB", data, chars, filter) != 0) return [];
            var result = new HashSet<ushort>();
            foreach (string id in new string(ids).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (TargetIdentity.OwnPhysicalDevice(id, 0x109C)) result.Add(0x109C);
                if (TargetIdentity.OwnPhysicalDevice(id, 0x1004)) result.Add(0x1004);
                if (TargetIdentity.OwnPhysicalDevice(id, 0x6701) ||
                    id.StartsWith(TargetIdentity.HardwareId(0x6701) + @"&MI_00", StringComparison.OrdinalIgnoreCase))
                    result.Add(0x6701);
            }
            return result;
        }

        internal static string GameSirReceiver(string path,ushort product=0x109C)
        {
            if (string.IsNullOrEmpty(path) || !path.StartsWith(@"\\?\", StringComparison.Ordinal)) return null;
            nint list = SetupDiCreateDeviceInfoList(0, 0);
            if (list == -1) return null;
            try
            {
                InterfaceData deviceInterface = new() { Size = (uint)sizeof(InterfaceData) };
                if (!SetupDiOpenDeviceInterfaceW(list, path, 0, ref deviceInterface)) return null;
                DevInfo deviceInfo = new() { Size = (uint)sizeof(DevInfo) };
                SetupDiGetDeviceInterfaceDetailW(list, ref deviceInterface, 0, 0, out uint size, ref deviceInfo);
                if (size is < 8 or > 32768) return null;
                nint detail = Marshal.AllocHGlobal((int)size);
                try
                {
                    Marshal.WriteInt32(detail, 8); // SP_DEVICE_INTERFACE_DETAIL_DATA_W, Windows x64.
                    if (!SetupDiGetDeviceInterfaceDetailW(list, ref deviceInterface, detail, size, out _, ref deviceInfo))
                        return null;
                }
                finally { Marshal.FreeHGlobal(detail); }
                uint node = deviceInfo.Node;
                for (int depth = 0; depth < 16; depth++)
                {
                    var id = new StringBuilder(256);
                    if (CM_Get_Device_IDW(node, id, id.Capacity, 0) != 0) return null;
                    string instance = id.ToString();
                    if (TargetIdentity.OwnPhysicalDevice(instance, product))
                    {
                        byte[] service = new byte[256];
                        uint bytes = (uint)service.Length;
                        if (CM_Get_DevNode_Registry_PropertyW(node, 5, out uint type, service, ref bytes, 0) != 0 ||
                            type != 1 || bytes < 2 || bytes > service.Length) return null;
                        string driver=Encoding.Unicode.GetString(service,0,(int)bytes).TrimEnd('\0');
                        if(!driver.Equals("dc1-controller",StringComparison.OrdinalIgnoreCase))return null;
                        if(product==0x1004)
                        {
                            // Shared VID/PID: keep the existing motion helper's
                            // hardware revision approval, not merely the driver name.
                            byte[] hardware=new byte[4096];uint length=(uint)hardware.Length;
                            if(CM_Get_DevNode_Registry_PropertyW(node,2,out uint kind,hardware,ref length,0)!=0||
                                kind!=7||length<2||length>hardware.Length)return null;
                            string[] ids=Encoding.Unicode.GetString(hardware,0,(int)length).Split('\0',StringSplitOptions.RemoveEmptyEntries);
                            var inventory=new TargetIdentity.Inventory(true);
                            inventory.Inspect(instance,ids,driver,null);
                            if(inventory.Select().Instance!=instance)return null;
                        }
                        return instance;
                    }
                    if (CM_Get_Parent(out uint parent, node, 0) != 0 || parent == node) return null;
                    node = parent;
                }
                return null;
            }
            finally { SetupDiDestroyDeviceInfoList(list); }
        }

        [DllImport("setupapi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern nint SetupDiCreateDeviceInfoList(nint cls, nint hwnd);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiOpenDeviceInterfaceW(nint set, string path, uint flags, ref InterfaceData data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiGetDeviceInterfaceDetailW(nint set, ref InterfaceData iface,
            nint detail, uint bufferSize, out uint required, ref DevInfo device);
        [DllImport("setupapi.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern bool SetupDiDestroyDeviceInfoList(nint set);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_Device_ID_ListW(string filter, char* list, uint size, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_Device_IDW(uint node, StringBuilder id, int capacity, uint flags);
        [DllImport("cfgmgr32.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern uint CM_Get_DevNode_Registry_PropertyW(uint node, uint property, out uint type,
            [Out] byte[] value, ref uint size, uint flags);
    }
}
