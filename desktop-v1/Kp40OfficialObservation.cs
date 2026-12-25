using System.Runtime.InteropServices;

namespace G7Pro;

// Probe4 evidence is restricted to the player's stated ordinary iControl
// session. This is not a controller provider and never issues a HID request.
internal enum Kp40OfficialMapping
{
    NormalNoMapping,
    ExistingLeftStick,
    ExistingRightStick,
    ExistingOtherOrUnknown
}

internal static class Kp40OfficialObservation
{
    internal static readonly string[] MappingLabels=[
        "普通体感页已打开 · 未启用体感映射/没有选项",
        "普通体感页已打开 · 现有映射到左摇杆",
        "普通体感页已打开 · 现有映射到右摇杆",
        "普通体感页已打开 · 现有其他映射/目标未知"
    ];
    internal static string Label(Kp40OfficialMapping mapping)=>MappingLabels[(int)mapping];

    internal static readonly string[] Phases=[
        "摆正静止，松开所有按键、扳机和摇杆",
        "不碰摇杆，像方向盘一样向右转约90度，停住",
        "不碰摇杆，从右转回中位、再向左转约90度，停住",
        "回到中位，双手不碰摇杆，保持静止",
        "保持手柄静止，仅反复按下、松开 LT",
        "保持手柄静止，仅反复按下、松开 RT",
        "保持手柄静止，仅拨动左摇杆（左右/上下），松开",
        "保持手柄静止，仅拨动右摇杆（左右/上下），松开"
    ];
    internal static readonly int[] Seconds=[5,4,5,4,4,4,4,4];

    // xinput1_4.dll, System32 only, XINPUT_STATE exactly as defined by Windows.
    // XInputGetState is the sole import here: read-only, no vibration/output.
    [StructLayout(LayoutKind.Sequential)]
    internal struct XState
    {
        internal uint Packet;
        internal ushort Buttons;
        internal byte LT,RT;
        internal short LX,LY,RX,RY;
    }
    [DllImport("xinput1_4.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint XInputGetState(uint index,out XState state);
    private static (uint Code, XState State) Read(uint slot)
    {
        uint code=XInputGetState(slot,out var state);
        return (code,state);
    }
    internal static bool UniqueSlot(int expected,Func<uint,(uint Code,XState State)> read,out XState state)
    {
        state=default;
        if(expected is <0 or >3)return false;
        bool found=false;
        for(uint i=0;i<4;i++)
        {
            var r=read(i);
            if(r.Code==1167)continue;
            // Unknown Windows errors, another slot, or the absent original slot
            // invalidate the comparator instead of padding the stats with zeros.
            if(r.Code!=0||i!=expected||found)return false;
            found=true;state=r.State;
        }
        return found;
    }
    internal sealed class SlotChangedException:Exception {}

    // Aggregate native counts ONLY (not angles, not raw/absolute samples,
    // not packet numbers or sequence). Compare all six axes to the first
    // stationary phase so both momentary and held mapped-stick shifts survive.
    internal sealed class Summary
    {
        private readonly int[] low=new int[6],high=new int[6];
        private readonly long[] sum=new long[6];
        internal int Count {get;private set;}
        private static readonly string[] Names=["LT","RT","LX","LY","RX","RY"];
        internal void Add(XState state)
        {
            if(Count>=4096)return;
            int[] values=[state.LT,state.RT,state.LX,state.LY,state.RX,state.RY];
            for(int i=0;i<values.Length;i++)
            {
                low[i]=Count==0?values[i]:Math.Min(low[i],values[i]);
                high[i]=Count==0?values[i]:Math.Max(high[i],values[i]);
                sum[i]+=values[i];
            }
            Count++;
        }
        internal string Describe(Summary baseline)
        {
            if(Count<3)return "统计不足(<3样本)";
            var fields=new List<string>();
            for(int i=0;i<Names.Length;i++)
            {
                string delta=baseline?.Count>=3?((int)Math.Round((double)sum[i]/Count-(double)baseline.sum[i]/baseline.Count)).ToString(System.Globalization.CultureInfo.InvariantCulture):"?";
                fields.Add(Names[i]+"="+(high[i]-low[i]).ToString(System.Globalization.CultureInfo.InvariantCulture)+"/"+delta);
            }
            return string.Join(" ",fields);
        }
    }
    internal static async Task Observe(int slot,Summary summary,CancellationToken token,Func<bool> busy)
    {
        try
        {
            while(!token.IsCancellationRequested&&!busy())
            {
                if(!UniqueSlot(slot,Read,out var state))throw new SlotChangedException();
                summary.Add(state);
                await Task.Delay(40,token).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
    }
    internal static bool Verify()
    {
        var expected=new XState{Packet=0x1234abcd,LT=12,RT=23,LX=16000,LY=-15000,RX=-32100,RY=30000,Buttons=0xFFFF};
        var a=new Summary();var b=new Summary();var unknown=new Summary();
        for(int i=0;i<4;i++)
        {
            a.Add(expected);
            // Fixed offsets relative to intentionally nonzero stationary data.
            // Includes held right stick shift (span=0), plus dynamic left axis.
            b.Add(new XState{LT=(byte)(i%2==0?12:32),RT=23,LX=(short)(i%2==0?15900:16100),
                LY=-15000,RX=-31000,RY=30000});
        }
        bool privacy=b.Describe(a)=="LT=20/10 RT=0/0 LX=200/0 LY=0/0 RX=0/1100 RY=0/0" &&
            a.Describe(a)=="LT=0/0 RT=0/0 LX=0/0 LY=0/0 RX=0/0 RY=0/0" &&
            unknown.Describe(a).Contains("统计不足") && b.Describe(unknown).Contains("RX=0/?");
        bool single=UniqueSlot(2,i=>i==2?(0u,expected):(1167u,default),out var sample)&&
            sample.LT==12&&sample.RX==-32100;
        return privacy&&single&&Marshal.SizeOf<XState>()==16&&
            !UniqueSlot(2,i=>i is 1 or 2?(0u,expected):(1167u,default),out _)&&
            !UniqueSlot(2,i=>i==1?(0u,expected):(1167u,default),out _)&&
            !UniqueSlot(2,i=>i==2?(5u,default):(1167u,default),out _);
    }
}
