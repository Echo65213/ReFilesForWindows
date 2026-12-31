using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TimeBackup;

/// <summary>
/// Provides instant, crisp, zero-lag pixel mouse-wheel scrolling (Win11 Explorer feel)
/// without inertia drift or boundary reversal stutter.
/// </summary>
public static class SmoothScroll
{
    public static readonly DependencyProperty EnableProperty=DependencyProperty.RegisterAttached(
        "Enable",typeof(bool),typeof(SmoothScroll),new PropertyMetadata(false,OnEnableChanged));

    public static bool GetEnable(DependencyObject obj)=>(bool)obj.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject obj,bool value)=>obj.SetValue(EnableProperty,value);

    static readonly DependencyProperty CachedViewerProperty=DependencyProperty.RegisterAttached(
        "CachedViewer",typeof(WeakReference<ScrollViewer>),typeof(SmoothScroll));

    static void OnEnableChanged(DependencyObject d,DependencyPropertyChangedEventArgs e)
    {
        if(d is not UIElement el)return;
        if((bool)e.NewValue)el.PreviewMouseWheel+=OnPreviewMouseWheel;
        else {el.PreviewMouseWheel-=OnPreviewMouseWheel;el.ClearValue(CachedViewerProperty);}
    }

    static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if(root is ScrollViewer sv)return sv;
        int count=VisualTreeHelper.GetChildrenCount(root);
        for(int i=0;i<count;i++){
            var found=FindScrollViewer(VisualTreeHelper.GetChild(root,i));
            if(found!=null)return found;
        }
        return null;
    }

    internal static ScrollViewer? ResolveScrollViewer(DependencyObject d)
    {
        if(d.GetValue(CachedViewerProperty) is WeakReference<ScrollViewer> weak&&weak.TryGetTarget(out var cached)&&cached.IsLoaded)
            return cached;
        var found=FindScrollViewer(d);
        if(found!=null)d.SetValue(CachedViewerProperty,new WeakReference<ScrollViewer>(found));
        return found;
    }

    static void OnPreviewMouseWheel(object sender,MouseWheelEventArgs e)
    {
        if(e.Handled||Keyboard.Modifiers!=ModifierKeys.None||sender is not DependencyObject d)return;
        if(ResolveScrollViewer(d) is not ScrollViewer sv||sv.ScrollableHeight<=0)return;

        // Standard mouse wheel detent (120) moves ~70 px (approx. 2 file rows) immediately.
        // High-resolution precision touchpads send small deltas and move proportionally.
        double deltaPx=Math.Abs(e.Delta)<40?-e.Delta*0.8:-e.Delta*(70.0/120.0);
        double next=Math.Clamp(sv.VerticalOffset+deltaPx,0,sv.ScrollableHeight);
        sv.ScrollToVerticalOffset(next);
        e.Handled=true;
    }
}
