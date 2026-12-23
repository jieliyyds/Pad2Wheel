using G7Probe;

namespace G7Pro;

// Labels and state arrays follow Microsoft.GameInput 3.5.283 GameInput.h.
// No ordinal or vendor fallback for unidentified inputs.
internal sealed record GenericSwitchLabels(int Kind, int[] Labels);
internal sealed record GenericControllerLabels(int[] Axes, int[] Buttons, GenericSwitchLabels[] Switches)
{
    internal string Describe() => $"axes=[{string.Join(",",Axes)}]; buttons=[{string.Join(",",Buttons)}]; switches=[" +
        string.Join(";", Switches.Select(s => $"{s.Kind}:{string.Join(",",s.Labels)}")) + "]";
}
internal sealed class GameInputGenericLayout
{
    private readonly int left, right, dpad;
    private readonly bool leftInvert,rightInvert;
    private readonly int[] keys;
    private readonly int[] learnedSwitches;
    private readonly int learnedNeutral;
    internal bool NeedsCapture { get; }
    internal bool NeedsAxisCapture => NeedsCapture && left<0;
    internal bool Captured => learnedSwitches != null;
    internal int AxisCount {get;}
    internal int ButtonCount {get;}
    internal int SwitchCount {get;}
    private GameInputGenericLayout(GenericControllerLabels labels, int left, int right, int[] keys, int dpad, bool needsCapture=false, int[] learnedSwitches=null, int learnedNeutral=-1,bool leftInvert=false,bool rightInvert=false)
    {
        AxisCount=labels.Axes.Length; ButtonCount=labels.Buttons.Length; SwitchCount=labels.Switches.Length;
        this.left=left; this.right=right; this.keys=keys; this.dpad=dpad; NeedsCapture=needsCapture; this.learnedSwitches=learnedSwitches; this.learnedNeutral=learnedNeutral; this.leftInvert=leftInvert; this.rightInvert=rightInvert;
    }

    // Each semantic role needs exactly one label from its allowed explicit aliases.
    private static int Unique(int[] labels, params int[] aliases)
    {
        int index=-1;
        for(int i=0;i<labels.Length;i++) if(aliases.Contains(labels[i]))
        { if(index!=-1)return -2; index=i; }
        return index;
    }
    internal static GameInputGenericLayout Bind(GenericControllerLabels labels)
    {
        if (labels==null || labels.Axes.Length is <2 or >64 || labels.Buttons.Length is <10 or >128 ||
            labels.Switches.Length >16) return null;
        // XboxLeftTrigger=16, XboxRightTrigger=19, LT=110, RT=116.
        // The label must identify an analog *axis*, not a trigger button.
        int lt=Unique(labels.Axes,16,110), rt=Unique(labels.Axes,19,116);
        if(lt<0||rt<0||lt==rt)return null;
        // Existing Pad output order A B X Y LB RB View Menu LS RS Up Down Left Right.
        int[][] aliases=[[7],[8],[9],[10],[15,109],[18,115],[5,100,2,101],[4,99,3,102],[17,111],[20,117],
            [11,83,105],[12,84,106],[13,85,107],[14,86,108]];
        int[] keys=aliases.Select(group=>Unique(labels.Buttons,group)).ToArray();
        if(keys.Take(10).Any(i=>i<0) || keys.Any(i=>i==-2))return null;
        int dpad=-1;
        // A fully identified button D-pad is valid. Otherwise require a single
        // 4/8-way switch with exact cardinal labels. Do not infer from switch count.
        if(keys.Skip(10).Any(i=>i<0))
        {
            if(keys.Skip(10).Any(i=>i>=0))return null; // no split/mixed D-pad guessing
            for(int i=0;i<labels.Switches.Length;i++)
            {
                var sw=labels.Switches[i];
                if(sw.Kind is not (1 or 2) || sw.Labels.Length!=8)continue;
                // GameInputSwitchPosition 1=Up,3=Right,5=Down,7=Left;
                // switch metadata labels are eight non-center positions.
                if(!aliases[10].Contains(sw.Labels[0]) || !aliases[13].Contains(sw.Labels[2]) ||
                   !aliases[11].Contains(sw.Labels[4]) || !aliases[12].Contains(sw.Labels[6]))continue;
                if(dpad!=-1)return null;
                dpad=i;
            }
            if(dpad<0)return null;
        }
        return new(labels,lt,rt,keys,dpad);
    }

    // Exact endpoint shape observed in the black 109C receiver diagnostic.
    // Physical topology and advertised endpoint IDs are checked by G7GameInput.
    // Only triggers are established; the observed neutral hat is 1, not the
    // SDK-defined center 0. Do not infer any button or hat order.
    internal static bool ExactUnlabelled(GenericControllerLabels l) =>
        l!=null && l.Axes.Length==6 && l.Axes.All(x=>x==0) &&
        l.Buttons.Length==16 && l.Buttons.All(x=>x==0) &&
        l.Switches.Length==1 && l.Switches[0].Kind==-1 &&
        l.Switches[0].Labels.Length==8 && l.Switches[0].Labels.All(x=>x==0);

    internal static GameInputGenericLayout Probe109C(GenericControllerLabels l) =>
        ExactUnlabelled(l) ? new(l,4,5,Enumerable.Repeat(-1,14).ToArray(),-1,true) : null;

    // The 1004 report confirms only array shape. Until the user captures BOTH
    // trigger axes, no ordinal or polarity is assumed and no Pad can be read.
    internal static GameInputGenericLayout Probe1004(GenericControllerLabels l) =>
        ExactUnlabelled(l) ? new(l,-1,-1,Enumerable.Repeat(-1,14).ToArray(),-1,true) : null;

    internal readonly record struct TriggerAxis(int Index,bool Invert)
    {
        internal bool Valid=>Index is >=0 and <6;
        internal float Value(float[] values)=>Invert?1-values[Index]:values[Index];
    }
    internal static bool ValidAxes(float[] values)=>values is {Length:6}&&values.All(x=>float.IsFinite(x)&&x is >=0 and <=1);
    internal static bool Near(float[] a,float[] b,float tolerance=.06f)
        => ValidAxes(a)&&ValidAxes(b)&&Enumerable.Range(0,6).All(i=>Math.Abs(a[i]-b[i])<=tolerance);
    // Exactly one axis, resting at one endpoint, reaching the opposite endpoint.
    // Centered sticks, partial movements and correlated axes never qualify.
    internal static TriggerAxis? ObserveTrigger(float[] neutral,float[] pushed)
    {
        if(!ValidAxes(neutral)||!ValidAxes(pushed))return null;
        var moved=Enumerable.Range(0,6).Where(i=>Math.Abs(neutral[i]-pushed[i])>.10f).ToArray();
        if(moved.Length!=1)return null;
        int at=moved[0];
        return neutral[at]<=.05f&&pushed[at]>=.90f ? new TriggerAxis(at,false) :
            neutral[at]>=.95f&&pushed[at]<=.10f ? new TriggerAxis(at,true) : null;
    }
    internal static bool DualTrigger(float[] neutral,float[] pushed,TriggerAxis left,TriggerAxis right)
        => ValidAxes(neutral)&&ValidAxes(pushed)&&left.Valid&&right.Valid&&left.Index!=right.Index&&
            left.Value(neutral)<=.05f&&right.Value(neutral)<=.05f&&left.Value(pushed)>=.90f&&right.Value(pushed)>=.90f&&
            Enumerable.Range(0,6).Where(i=>i!=left.Index&&i!=right.Index).All(i=>Math.Abs(neutral[i]-pushed[i])<=.10f);
    internal static bool Released(float[] axes,TriggerAxis left,TriggerAxis right)
        => ValidAxes(axes)&&left.Valid&&right.Valid&&left.Index!=right.Index&&left.Value(axes)<=.05f&&right.Value(axes)<=.05f;

    // Map ten buttons, then the four D-pad cardinal directions. A direction
    // may be a unique button or a unique switch state. No guessed ordinals.
    // Codes 0..15 identify buttons; 16..24 identify observed switch values.
    internal static GameInputGenericLayout FromCapture(int[] codes, int neutral,int left=4,int right=5,bool leftInvert=false,bool rightInvert=false)
    {
        if(left is <0 or >=6 || right is <0 or >=6 || left==right || codes==null||codes.Length!=14||neutral is <0 or >8||
           codes.Take(10).Any(x=>x is <0 or >15)||codes.Skip(10).Any(x=>x is <0 or >24)||
           codes.Distinct().Count()!=14||codes.Contains(16+neutral))return null;
        var allButtons=codes.Skip(10).All(x=>x<16);
        var allSwitch=codes.Skip(10).All(x=>x>=16);
        if(!allButtons&&!allSwitch)return null;
        var labels=new GenericControllerLabels(new int[6],new int[16],[new(-1,new int[8])]);
        return new(labels,left,right,codes.Select(x=>x<16?x:-1).ToArray(),-1,false,
            allSwitch?codes.Skip(10).Select(x=>x-16).ToArray():[],neutral,leftInvert,rightInvert);
    }

    internal static int CaptureCode(byte[] buttons, int state, int neutral, bool allowSwitch)
    {
        if(buttons.Length!=16||buttons.Any(x=>x>1)||state is <0 or >8)return -2;
        int[] active=Enumerable.Range(0,16).Where(i=>buttons[i]==1).ToArray();
        if(state!=neutral) return allowSwitch && active.Length==0?16+state:-2;
        return active.Length==0?-1:active.Length==1?active[0]:-2;
    }

    internal bool Read(ReadOnlySpan<float> axes, ReadOnlySpan<byte> buttons, ReadOnlySpan<int> switches, out Pad pad,bool requireCapturedNeutral=false)
    {
        pad=default;
        if(NeedsAxisCapture || axes.Length!=AxisCount || buttons.Length!=ButtonCount || switches.Length!=SwitchCount)return false;
        if(requireCapturedNeutral && Captured && (switches[0]!=learnedNeutral || buttons.ContainsAnyExcept((byte)0)))return false;
        float l=leftInvert?1-axes[left]:axes[left],r=rightInvert?1-axes[right]:axes[right];
        if(!float.IsFinite(l)||!float.IsFinite(r)||l is <0 or >1||r is <0 or >1)return false;
        uint flags=0;
        for(int i=0;i<keys.Length;i++)
        {
            if(keys[i]<0)continue;
            byte pressed=buttons[keys[i]];
            if(pressed>1)return false;
            if(pressed==1) flags|=1u<<i;
        }
        if(dpad>=0)
        {
            int value=switches[dpad];
            if(value is <0 or >8)return false;
            if(value is 1 or 2 or 8)flags|=1u<<10; // up
            if(value is 4 or 5 or 6)flags|=1u<<11; // down
            if(value is 6 or 7 or 8)flags|=1u<<12; // left
            if(value is 2 or 3 or 4)flags|=1u<<13; // right
        }
        // For the learned generic device, unknown switch states (including
        // unvalidated diagonals) are neutral; no phantom up at idle.
        if(learnedSwitches is { Length:4 })
        {
            int value=switches[0];
            if(value is <0 or >8)return false;
            for(int i=0;i<4;i++) if(value==learnedSwitches[i]) flags|=1u<<(10+i);
        }
        pad.Brake=(byte)MathF.Round(l*255); pad.Throttle=(byte)MathF.Round(r*255); pad.Buttons=flags;
        return true;
    }

    internal static bool Verify()
    {
        int[] buttons=[10,9,8,7,17,20,4,5,18,15,14,13,12,11]; // deliberately shuffled
        var metadata=new GenericControllerLabels([19,-1,16],buttons,[]);
        var layout=Bind(metadata);
        byte[] states=new byte[14];states[3]=1;states[9]=1;states[10]=1;
        if(layout==null || !layout.Read([.25f,.5f,.75f],states,[],out var pad) ||
            pad.Throttle!=64||pad.Brake!=191||pad.Buttons!=((1u<<0)|(1u<<4)|(1u<<13)))return false;
        if(layout.Read([float.NaN,.5f,.75f],states,[],out _) ||
            layout.Read([.25f,.5f],states,[],out _) ||
            Bind(metadata with {Axes=[16,19,110]})!=null || Bind(metadata with {Axes=[16,-1]})!=null ||
            Bind(metadata with {Buttons=[..buttons,15]})!=null)return false;
        var switchMetadata=new GenericControllerLabels([16,19],buttons.Take(10).ToArray(),
            [new(2,[11,0,14,0,12,0,13,0])]);
        var viaSwitch=Bind(switchMetadata);
        if(viaSwitch==null||!viaSwitch.Read([1f,1f],new byte[10],[8],out var s)||
            s.Throttle!=255||s.Brake!=255||s.Buttons!=((1u<<10)|(1u<<12))||
            viaSwitch.Read([1f,1f],new byte[10],[9],out _)||
            Bind(switchMetadata with {Switches=[new(2,new int[8])]})!=null||
            Bind(switchMetadata with {Switches=[switchMetadata.Switches[0],switchMetadata.Switches[0]]})!=null)return false;
        var actual=new GenericControllerLabels(new int[6],new int[16],[new(-1,new int[8])]);
        var pending=Probe109C(actual);
        if(pending?.NeedsCapture!=true||Probe109C(actual with{Axes=new int[5]})!=null||
           !pending.Read([.5f,.5f,.5f,.5f,0,0],new byte[16],[1],out var idle)||idle.Buttons!=0)return false;
        int[] codes=[3,2,1,0,5,4,6,7,9,8,16,18,19,20];
        var learned=FromCapture(codes,1);
        var states16=new byte[16];states16[3]=1;
        if(learned==null||!learned.Read([.5f,.5f,.5f,.5f,1,1],states16,[1],out var dual)||
           dual.Buttons!=1||dual.Brake!=255||dual.Throttle!=255||
           learned.Read([.5f,.5f,.5f,.5f,0,0],states16,[1],out _,true)||
           learned.Read([.5f,.5f,.5f,.5f,0,0],new byte[16],[0],out _,true)||
           !learned.Read([.5f,.5f,.5f,.5f,0,0],new byte[16],[1],out _,true)||
           !learned.Read([.5f,.5f,.5f,.5f,0,0],new byte[16],[0],out var up)||up.Buttons!=(1u<<10)||
           FromCapture(codes.Select((x,i)=>i==13?codes[12]:x).ToArray(),1)!=null||
           FromCapture(codes.Select((x,i)=>i==13?17:x).ToArray(),1)!=null||
           !learned.Read([.5f,.5f,.5f,.5f,0,0],new byte[16],[8],out var unknownHat)||unknownHat.Buttons!=0||
           CaptureCode(new byte[16],1,1,true)!=-1||
           CaptureCode(new byte[16],0,1,true)!=16||
           CaptureCode(new byte[16],0,1,false)!=-2||
           CaptureCode(states16,1,1,false)!=3||
           CaptureCode(states16,0,1,true)!=-2)return false;
        return true;
    }
}
