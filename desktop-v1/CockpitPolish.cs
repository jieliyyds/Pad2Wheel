using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace G7Pro;

// Presentation-only effects; never observe or write the engine, routing or game files.
// Static materials are frozen. All motion is finite and uses the WPF compositor;
// there are no new frame timers, asynchronous actions or input filters.
internal static class CockpitPolish
{
    private static readonly ConcurrentDictionary<Color, Brush> finishes = new();
    private static readonly ConcurrentDictionary<Color, Brush> rims = new();
    private static readonly ConcurrentDictionary<Color, Brush> pedals = new();
    private static readonly ConditionalWeakTable<FrameworkElement, List<FrameworkElement>> entrances = new();
    internal static bool MotionAllowed(bool active, bool verifying) =>
        active && !verifying && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    internal static Color Mix(Color from, Color to, double amount)
    {
        static byte Blend(byte a, byte b, double f) => (byte)Math.Clamp((int)Math.Round(a + (b - a) * f), 0, 255);
        return Color.FromArgb(Blend(from.A, to.A, amount), Blend(from.R, to.R, amount),
            Blend(from.G, to.G, amount), Blend(from.B, to.B, amount));
    }
    internal static SolidColorBrush Tint(Brush brush, byte alpha)
    {
        if (brush is not SolidColorBrush solid) return Brushes.Transparent;
        var color = solid.Color;
        var result = new SolidColorBrush(Color.FromArgb((byte)(alpha*color.A/255),color.R,color.G,color.B));
        result.Freeze();
        return result;
    }
    internal static bool IsLight(Color c) => .2126*c.R + .7152*c.G + .0722*c.B > 150;

    // Like powder-coated metal: a quiet upper highlight, a deeper lower face.
    internal static Brush Finish(Brush source)
    {
        if (SystemParameters.HighContrast || source is not SolidColorBrush solid || solid.Color.A != 255) return source;
        var c=solid.Color;
        if (finishes.TryGetValue(c,out var existing)) return existing;
        bool light=IsLight(c);
        var material=new LinearGradientBrush { StartPoint=new Point(.12,0), EndPoint=new Point(.86,1) };
        material.GradientStops.Add(new GradientStop(Mix(c,Colors.White,light ? .06 : .052),0));
        material.GradientStops.Add(new GradientStop(c,.38));
        material.GradientStops.Add(new GradientStop(Mix(c,Colors.Black,light ? .035 : .16),1));
        material.Freeze();
        return finishes.GetOrAdd(c,material);
    }
    internal static Brush Rim(Brush source)
    {
        if (source is not SolidColorBrush solid) return Brushes.Transparent;
        if (rims.TryGetValue(solid.Color,out var cached)) return cached;
        var b=Tint(Brushes.White,IsLight(solid.Color) ? (byte)120 : (byte)22);
        return rims.GetOrAdd(solid.Color,b);
    }
    internal static Brush PedalFill(Brush source)
    {
        if (SystemParameters.HighContrast || source is not SolidColorBrush solid) return source;
        if (pedals.TryGetValue(solid.Color,out var existing)) return existing;
        var b=new LinearGradientBrush { StartPoint=new Point(0,0), EndPoint=new Point(0,1) };
        b.GradientStops.Add(new GradientStop(Mix(solid.Color,Colors.White,.20),0));
        b.GradientStops.Add(new GradientStop(solid.Color,.36));
        b.GradientStops.Add(new GradientStop(Mix(solid.Color,Colors.Black,.23),1));
        b.Freeze();
        return pedals.GetOrAdd(solid.Color,b);
    }
    private static DoubleAnimation Ease(double from,double to,int ms) => new(from,to,TimeSpan.FromMilliseconds(ms))
    { FillBehavior=FillBehavior.Stop,EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut} };

    internal static void Enter(FrameworkElement root,bool allow,bool live=false)
    {
        if (root is null) return;
        CancelEntrance(root);
        if (!allow) return;
        // Motion Primitives-style stagger: animate only the existing panel group,
        // no copies, layout transforms, blur effects or delayed input targets.
        // Keep live instruments completely legible during a page return.
        var group = !live && root is Canvas canvas
            ? canvas.Children.OfType<CutPanel>().OrderBy(Canvas.GetTop).ThenBy(Canvas.GetLeft)
                .Cast<FrameworkElement>().Take(6).ToArray()
            : Array.Empty<FrameworkElement>();
        if(group.Length>0) Stagger(root,group,allow);
        else AnimateEntrance(root,[root],live);
    }

    internal static void Stagger(FrameworkElement root,IEnumerable<FrameworkElement> elements,bool allow)
    {
        CancelEntrance(root);
        if(!allow)return;
        AnimateEntrance(root,elements.Take(8).ToArray(),false);
    }

    private static void AnimateEntrance(FrameworkElement root,IReadOnlyList<FrameworkElement> elements,bool live)
    {
        var animated = entrances.GetOrCreateValue(root);
        int i=0;
        foreach(var element in elements)
        {
            if(DependencyPropertyHelper.GetValueSource(element,UIElement.OpacityProperty).IsAnimated)continue;
            double opacity=element.Opacity;
            int delay=live?0:Math.Min(120,i++*30);
            int duration=live?145:280;
            var fade=new DoubleAnimationUsingKeyFrames
            {
                Duration=TimeSpan.FromMilliseconds(delay+duration),FillBehavior=FillBehavior.Stop
            };
            fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(opacity*(live ? .92 : .59),KeyTime.FromTimeSpan(TimeSpan.Zero)));
            if(delay>0)fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(opacity*.59,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
            fade.KeyFrames.Add(new EasingDoubleKeyFrame(opacity,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay+duration)),
                new CubicEase{EasingMode=EasingMode.EaseOut}));
            animated.Add(element);
            fade.Completed+=(_,_) =>
            {
                if(!entrances.TryGetValue(root,out var current)||!ReferenceEquals(animated,current))return;
                element.BeginAnimation(UIElement.OpacityProperty,null);
                animated.Remove(element);
                if(animated.Count==0)entrances.Remove(root);
            };
            element.BeginAnimation(UIElement.OpacityProperty,fade,HandoffBehavior.SnapshotAndReplace);
        }
    }
    internal static void CancelEntrance(FrameworkElement root)
    {
        if(root==null||!entrances.TryGetValue(root,out var animated))return;
        foreach(var element in animated)element.BeginAnimation(UIElement.OpacityProperty,null);
        entrances.Remove(root);
    }
    internal static void SelectMark(Border mark,bool selected,bool animate,bool fromRight)
    {
        if (mark.RenderTransform is not ScaleTransform stretch) return;
        stretch.BeginAnimation(ScaleTransform.ScaleXProperty,null);
        if (!selected || !animate) return;
        mark.RenderTransformOrigin = new Point(fromRight ? 1 : 0,.5);
        stretch.BeginAnimation(ScaleTransform.ScaleXProperty,Ease(.25,1,165),HandoffBehavior.SnapshotAndReplace);
    }
    internal static void Pulse(FrameworkElement overlay,bool allow,int ms=460,double peak=.9)
    {
        if(overlay is null)return;
        overlay.BeginAnimation(UIElement.OpacityProperty,null);
        overlay.Opacity=0;
        if(allow)overlay.BeginAnimation(UIElement.OpacityProperty,Ease(peak,0,ms),HandoffBehavior.SnapshotAndReplace);
    }
    internal static void SetSheen(Button button,bool allow,double value,int ms)
    {
        if(button?.IsLoaded!=true)return;
        if(button is CockpitButton cockpit) SetSheen(cockpit.Sheen,allow,value,ms);
        else if(button.Template?.FindName("MotionSheen",button) is FrameworkElement element) SetSheen(element,allow,value,ms);
    }
    internal static void SetSheen(FrameworkElement sheen,bool allow,double value,int ms)
    {
        if(sheen is null)return;
        if (!allow)
        {
            sheen.BeginAnimation(UIElement.OpacityProperty,null);
            sheen.Opacity=0;
            return;
        }
        double from=sheen.Opacity;
        if (Math.Abs(from-value)<.001 && Equals(sheen.GetAnimationBaseValue(UIElement.OpacityProperty),value)) return;
        sheen.BeginAnimation(UIElement.OpacityProperty,null);
        sheen.Opacity=value;
        if(Math.Abs(from-value)>.01)
            sheen.BeginAnimation(UIElement.OpacityProperty,Ease(from,value,ms),HandoffBehavior.SnapshotAndReplace);
    }
}

// All native Button behaviors (space, Enter, access keys, capture and automation) remain native.
// Observe actual visual-state properties, never preview, synthesize or defer an input event.
internal sealed class CockpitButton : Button
{
    internal bool PolishEnabled { get; init; }
    private FrameworkElement sheen;
    private MotionInk hintInk,tapInk;
    private string hintMode=MotionLook.Off;
    private Brush hintBrush;
    internal FrameworkElement Sheen => sheen;
    internal MotionInk HintInk => hintInk;
    internal MotionInk TapInk => tapInk;
    public CockpitButton()
    {
        Loaded+=(_,_)=>ApplyCue();
        Unloaded+=(_,_)=>{hintInk?.Clear();tapInk?.Clear();};
    }

    public override void OnApplyTemplate()
    {
        hintInk?.Clear();tapInk?.Clear();
        base.OnApplyTemplate();
        sheen=GetTemplateChild("MotionSheen") as FrameworkElement;
        hintInk=GetTemplateChild("MotionHint") as MotionInk;
        tapInk=GetTemplateChild("MotionTap") as MotionInk;
        ApplyCue();
    }
    internal void SetHint(string mode,Brush brush)
    {
        hintMode=mode; hintBrush=brush;
        ApplyCue();
    }
    internal void PlayTap(Point? origin=null)
    {
        if(IsEnabled)tapInk?.Play(MotionInk.Scene.Tap,Foreground,origin);
    }
    private void ApplyCue()
    {
        if(IsEnabled)hintInk?.Hint(hintMode,hintBrush);
        else hintInk?.Clear();
    }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if(e.Property==IsEnabledProperty) {ApplyCue();if(!IsEnabled)tapInk?.Clear();}
        if (!PolishEnabled || sheen is null || !IsLoaded ||
            (e.Property != IsPressedProperty && e.Property != IsMouseOverProperty &&
             e.Property != IsKeyboardFocusedProperty && e.Property != IsEnabledProperty)) return;
        var host=Window.GetWindow(this);
        bool active=IsEnabled && host?.IsActive==true && host.WindowState!=WindowState.Minimized;
        bool motion=CockpitPolish.MotionAllowed(active,false);
        double level=IsPressed ? 1 : IsMouseOver ? .72 : IsKeyboardFocused ? .47 : 0;
        CockpitPolish.SetSheen(sheen,motion,level,IsPressed ? 80 : 155);
        if(e.Property==IsPressedProperty && IsPressed && motion)
        {
            Point origin=new(.5,.5);
            if(IsMouseOver && System.Windows.Input.Mouse.LeftButton==System.Windows.Input.MouseButtonState.Pressed && ActualWidth>0&&ActualHeight>0)
            {
                var position=System.Windows.Input.Mouse.GetPosition(this);
                origin=new Point(position.X/ActualWidth,position.Y/ActualHeight);
            }
            PlayTap(origin);
        }
        if(!motion)tapInk?.Clear();
    }
}
