using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace G7Pro;

// A finite, non-interactive, retained-path highlight. The provided geometry is
// a copy of the real UI route. No traffic or device data is inferred from it.
internal sealed class MechanicalTrace : FrameworkElement
{
    private static readonly DependencyProperty PhaseProperty = DependencyProperty.Register(
        "Phase",typeof(double),typeof(MechanicalTrace),
        new FrameworkPropertyMetadata(1d,FrameworkPropertyMetadataOptions.AffectsRender));
    private readonly Point[] samples=new Point[65];
    private bool playing;
    private readonly Brush ink;
    internal MechanicalTrace(Geometry path,Brush color)
    {
        ink=color;IsHitTestVisible=false;Focusable=false;
        ClipToBounds=true;
        var guide=path.GetFlattenedPathGeometry();
        for(int i=0;i<samples.Length;i++)
            guide.GetPointAtFractionLength(i/(double)(samples.Length-1),out samples[i],out _);
        Unloaded+=(_,_)=>Clear();
    }

    internal void Play()
    {
        if(!IsLoaded||!IsVisible||SystemParameters.HighContrast||!SystemParameters.ClientAreaAnimation)return;
        playing=true;
        var move=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(470)){FillBehavior=FillBehavior.Stop};
        move.Completed+=(_,_)=>Clear();
        BeginAnimation(PhaseProperty,move,HandoffBehavior.SnapshotAndReplace);
    }
    internal void Clear()
    {
        playing=false;BeginAnimation(PhaseProperty,null);SetValue(PhaseProperty,1d);InvalidateVisual();
    }

    protected override void OnRender(DrawingContext d)
    {
        base.OnRender(d);
        if(!playing||!SystemParameters.ClientAreaAnimation||SystemParameters.HighContrast)return;
        double p=(double)GetValue(PhaseProperty);
        if(p>=1)return;
        int head=(int)Math.Round(64*p);
        for(int j=Math.Max(1,head-11);j<=head;j++)
        {
            byte alpha=(byte)Math.Clamp(255*(1-(head-j)/12d)*Math.Min(1,(1-p)*5)*Math.Min(1,p*8),0,255);
            d.DrawLine(new Pen(CockpitPolish.Tint(ink,(byte)(alpha*.16)),6),samples[j-1],samples[j]);
            d.DrawLine(new Pen(CockpitPolish.Tint(ink,alpha),2.3),samples[j-1],samples[j]);
        }
    }
}
