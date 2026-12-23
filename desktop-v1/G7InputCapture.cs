namespace G7Pro;

// Pure capture state machine, fed by the exact retained endpoint. No sample
// becomes a Pad until a completed independent two-trigger proof and all 14
// semantic buttons have been stored. 109C retains its previously proven axes.
internal sealed class G7InputCapture(bool learnAxes)
{
    private static readonly string[] Names=["A","B","X","Y","LB","RB","View（左小键）","Menu（右小键）","左摇杆按下（LS）","右摇杆按下（RS）","十字键上","十字键下","十字键左","十字键右"];
    internal int[] Codes {get;}=Enumerable.Repeat(-1,14).ToArray();
    internal int Neutral {get;private set;}=-1;
    internal GameInputGenericLayout.TriggerAxis Left {get;private set;}=new(4,false);
    internal GameInputGenericLayout.TriggerAxis Right {get;private set;}=new(5,false);
    private float[] baseline;
    private int phase,position,count,previous=-1,acceptedCode=-1;
    private bool waitRelease;
    private GameInputGenericLayout.TriggerAxis? observed;
    internal bool Complete=>phase==8;
    internal string Prompt {get;private set;}="先松开所有按键、方向键和扳机，不要移动摇杆。";

    internal void Missing()
    {
        count=0;previous=-1;observed=null;acceptedCode=-1;waitRelease=true;
        // A partial capture cannot survive a loss or unknown reading on the
        // newly supported receiver; restart the entire semantic proof.
        if(learnAxes&&!Complete)
        {
            phase=0;position=0;Neutral=-1;baseline=null;Array.Fill(Codes,-1);
            Prompt="输入暂不可读。请松开手柄所有按键和扳机，重新识别。";
        }
    }
    private bool Stable(bool valid,int frames=5)
    {
        if(!valid){count=0;return false;}
        return ++count>=frames;
    }
    private void Next(int next,string prompt){phase=next;count=0;previous=-1;observed=null;Prompt=prompt;}
    private void KeyPrompt()=>Prompt=$"{position+1}/14 只按 {Names[position]}，保持一下。";

    internal void Sample(float[] axes,byte[] buttons,int state)
    {
        if(Complete)return;
        if(!GameInputGenericLayout.ValidAxes(axes)||buttons is not {Length:16}||buttons.Any(b=>b>1)||state is <0 or >8)
        {Missing();return;}
        bool noKeys=buttons.All(b=>b==0);
        if(phase==0)
        {
            if(!noKeys||!learnAxes&&!GameInputGenericLayout.Released(axes,Left,Right))
            {count=0;baseline=null;previous=-1;return;}
            if(previous!=state || baseline==null || !GameInputGenericLayout.Near(baseline,axes))
            {previous=state;count=0;baseline=axes.ToArray();}
            if(!Stable(true,8))return;
            Neutral=state;baseline=axes.ToArray();
            if(learnAxes)Next(1,"1/3 只完全按下左扳机 LT（刹车），保持一下。");
            else{Next(7,"");waitRelease=false;KeyPrompt();}
            return;
        }
        if(phase is 1 or 3)
        {
            var axis=state==Neutral&&buttons.Count(b=>b==1)<=1?GameInputGenericLayout.ObserveTrigger(baseline,axes):null;
            if(phase==3&&axis?.Index==Left.Index)axis=null;
            if(axis==null){count=0;observed=null;return;}
            if(observed!=axis){count=0;observed=axis;}
            if(!Stable(true))return;
            if(phase==1){Left=axis.Value;Next(2,"已识别左扳机，请完全松开。");}
            else{Right=axis.Value;Next(4,"已识别右扳机，请完全松开。");}
            return;
        }
        if(phase is 2 or 4 or 6)
        {
            if(!Stable(noKeys&&state==Neutral&&GameInputGenericLayout.Near(baseline,axes)))return;
            if(phase==2)Next(3,"2/3 只完全按下右扳机 RT（油门），保持一下。");
            else if(phase==4)Next(5,"3/3 同时完全按下 LT 和 RT，验证双扳机独立输入。");
            else{Next(7,"");waitRelease=false;KeyPrompt();}
            return;
        }
        if(phase==5)
        {
            if(!Stable(state==Neutral&&buttons.Count(b=>b==1)<=2&&GameInputGenericLayout.DualTrigger(baseline,axes,Left,Right)))return;
            Next(6,"左右扳机均已识别，请完全松开。");return;
        }
        if(!GameInputGenericLayout.Released(axes,Left,Right))
        {acceptedCode=-1;waitRelease=true;count=0;previous=-1;Prompt="请完全松开扳机，再识别按键。";return;}
        int code=GameInputGenericLayout.CaptureCode(buttons,state,Neutral,position>=10);
        if(code==-2||(waitRelease&&acceptedCode>=0&&code>=0&&code!=acceptedCode))
        {
            acceptedCode=-1;waitRelease=true;count=0;previous=-2;
            Prompt=$"请完全松开，再单独按 {Names[position]}。";return;
        }
        if(code!=previous){previous=code;count=0;}
        if(!Stable(true))return;
        if(waitRelease&&code==-1)
        {
            if(acceptedCode>=0)
            {
                Codes[position++]=acceptedCode;acceptedCode=-1;
                if(position==14){Next(8,"识别完成。");return;}
            }
            waitRelease=false;count=0;KeyPrompt();
        }
        else if(!waitRelease&&code>=0)
        {
            if(Codes.Take(position).Contains(code))
            {acceptedCode=-1;waitRelease=true;count=0;Prompt=$"{position+1}/14 此输入已记录，请松开后按 {Names[position]}。";return;}
            acceptedCode=code;waitRelease=true;count=0;Prompt="已识别，请完全松开。";
        }
    }

    internal static (float[] Axes,byte[] Buttons,int State)[] FixtureFrames()
    {
        // Trigger indices deliberately differ from 109C; LT and RT also have
        // opposite polarities. Capture all 14 semantics, 4 cardinal hat states.
        float[] rest=[.5f,1,.5f,0,.5f,.5f], lt=[.5f,0,.5f,0,.5f,.5f],rt=[.5f,1,.5f,1,.5f,.5f],both=[.5f,0,.5f,1,.5f,.5f];
        var frames=new List<(float[],byte[],int)>();
        void Add(float[] axes,int button=-1,int state=1,int n=6)
        {for(int i=0;i<n;i++){var b=new byte[16];if(button>=0)b[button]=1;frames.Add((axes,b,state));}}
        Add(rest,n:9);Add(lt);Add(rest);Add(rt);Add(rest);Add(both);Add(rest);
        for(int b=0;b<10;b++){Add(rest,b);Add(rest);}
        foreach(int hat in new[]{0,2,3,4}){Add(rest,state:hat);Add(rest);}
        return [..frames];
    }
}
