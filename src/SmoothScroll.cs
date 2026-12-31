using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace TimeBackup;

/// <summary>
/// Provides high-refresh-rate pixel smooth mouse-wheel scrolling for virtualized lists
/// while keeping zero CPU overhead when idle and preserving native precision-touchpad input.
/// </summary>
public static class SmoothScroll
{
    sealed class State
    {
        public ScrollViewer? Viewer;
        public EventHandler? Handler;
        public double Target;
        public double LastApplied;
        public long LastTick;
        public bool Active;
    }

    static readonly ConditionalWeakTable<DependencyObject,State> States=new();

    public static readonly DependencyProperty EnableProperty=DependencyProperty.RegisterAttached(
        "Enable",typeof(bool),typeof(SmoothScroll),new PropertyMetadata(false,OnEnableChanged));

    public static bool GetEnable(DependencyObject obj)=>(bool)obj.GetValue(EnableProperty);
    public static void SetEnable(DependencyObject obj,bool value)=>obj.SetValue(EnableProperty,value);

    static void OnEnableChanged(DependencyObject d,DependencyPropertyChangedEventArgs e)
    {
        if(d is not UIElement el)return;
        if((bool)e.NewValue){
            el.PreviewMouseWheel+=OnPreviewMouseWheel;
            if(el is FrameworkElement fe)fe.Unloaded+=OnUnloaded;
        }else{
            el.PreviewMouseWheel-=OnPreviewMouseWheel;
            if(el is FrameworkElement fe)fe.Unloaded-=OnUnloaded;
            Stop(d);
        }
    }

    static void OnUnloaded(object sender,RoutedEventArgs e)
    {
        if(sender is DependencyObject d)Stop(d);
    }

    static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if(root is ScrollViewer sv)return sv;
        int count=VisualTreeHelper.GetChildrenCount(root);
        for(int i=0;i<count;i++){
            var child=VisualTreeHelper.GetChild(root,i);
            var found=FindScrollViewer(child);
            if(found!=null)return found;
        }
        return null;
    }

    static void OnPreviewMouseWheel(object sender,MouseWheelEventArgs e)
    {
        if(e.Handled||Keyboard.Modifiers!=ModifierKeys.None||sender is not DependencyObject d)return;
        var state=States.GetOrCreateValue(d);
        state.Viewer??=FindScrollViewer(d);
        if(state.Viewer is not ScrollViewer sv||sv.ScrollableHeight<=0)return;

        // Keep native instant tracking for high-resolution precision touchpads (small deltas).
        if(Math.Abs(e.Delta)<40){
            Stop(d);
            sv.ScrollToVerticalOffset(Math.Clamp(sv.VerticalOffset-e.Delta*0.8,0,sv.ScrollableHeight));
            e.Handled=true;
            return;
        }

        // Standard mouse wheel detent (Delta = 120) scrolls ~96 px smoothly.
        double step=e.Delta*0.8;
        if(!state.Active||Math.Abs(sv.VerticalOffset-state.LastApplied)>1.5){
            state.Target=sv.VerticalOffset;
            state.LastApplied=sv.VerticalOffset;
        }
        state.Target=Math.Clamp(state.Target-step,0,sv.ScrollableHeight);
        e.Handled=true;

        if(!state.Active){
            state.Active=true;
            state.LastTick=Stopwatch.GetTimestamp();
            state.Handler=Render;
            CompositionTarget.Rendering+=Render;
        }

        void Render(object? _,EventArgs __)
        {
            if(!state.Active||state.Viewer is not ScrollViewer viewer){
                Stop(d);
                return;
            }
            // If user dragged the scrollbar thumb externally, yield immediately.
            if(Math.Abs(viewer.VerticalOffset-state.LastApplied)>2.0){
                Stop(d);
                return;
            }
            long now=Stopwatch.GetTimestamp();
            double dt=Math.Clamp(Stopwatch.GetElapsedTime(state.LastTick,now).TotalSeconds,0.001,0.05);
            state.LastTick=now;

            double max=viewer.ScrollableHeight;
            state.Target=Math.Clamp(state.Target,0,max);
            double current=viewer.VerticalOffset;
            double diff=state.Target-current;
            if(Math.Abs(diff)<0.5){
                viewer.ScrollToVerticalOffset(state.Target);
                state.LastApplied=state.Target;
                Stop(d);
                return;
            }
            // Exponential damping independent of monitor refresh rate (60Hz–240Hz).
            double factor=1.0-Math.Exp(-22.0*dt);
            double next=current+diff*factor;
            viewer.ScrollToVerticalOffset(next);
            state.LastApplied=next;
        }
    }

    static void Stop(DependencyObject d)
    {
        if(States.TryGetValue(d,out var state)){
            state.Active=false;
            if(state.Handler!=null){
                CompositionTarget.Rendering-=state.Handler;
                state.Handler=null;
            }
        }
    }
}
