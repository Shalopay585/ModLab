using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;

namespace ModLab;

// Reserve Esc only while the foreground window belongs to this session.
// The status strip is a separate non-activating, click-through window.
internal sealed class Desktop : IDisposable
{
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr window,out int pid);
    [DllImport("user32")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32")] static extern bool RegisterHotKey(IntPtr window,int id,uint modifiers,uint key);
    [DllImport("user32")] static extern bool UnregisterHotKey(IntPtr window,int id);
    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr window,StringBuilder type,int size);
    [DllImport("user32")] static extern bool GetClientRect(IntPtr window,out RectI bounds);
    [DllImport("user32")] static extern bool ClientToScreen(IntPtr window,ref PointI point);
    [DllImport("user32")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32")] static extern bool ShowWindowAsync(IntPtr window,int command);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32")] static extern bool IsZoomed(IntPtr window);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr window,out RectI rect);
    [DllImport("user32")] static extern bool GetWindowPlacement(IntPtr window,ref Placement value);
    [DllImport("dwmapi")] static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int length);
    struct PointI { public int X,Y; }
    struct Placement { public int Length,Flags,Show; public PointI Min,Max; public RectI Normal; }
    static bool ClientBounds(IntPtr window,out RectI rect) {
        rect=default;
        var start=new PointI();
        if(IsIconic(window) || !GetClientRect(window,out var client) || !ClientToScreen(window,ref start)) return false;
        rect=new RectI {Left=start.X,Top=start.Y,Right=start.X+client.Right,Bottom=start.Y+client.Bottom};
        return true;
    }
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int w,int h,int flags);
    [DllImport("user32",EntryPoint="GetWindowLongPtrW")] static extern IntPtr GetStyle(IntPtr window,int index);
    [DllImport("user32",EntryPoint="SetWindowLongPtrW")] static extern IntPtr SetStyle(IntPtr window,int index,IntPtr value);
    struct RectI { public int Left,Top,Right,Bottom; }
    readonly Window hud=new() { WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,
        Topmost=true,ShowInTaskbar=false,ShowActivated=false,Focusable=false,Width=376,Height=82,
        Background=Brushes.Transparent,AllowsTransparency=true };
    readonly TextBlock label=new() { Foreground=Brushes.White,VerticalAlignment=VerticalAlignment.Center,
        FontFamily=new FontFamily("Segoe UI"),FontSize=14,FontWeight=FontWeights.SemiBold,
        TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(13,0,13,0) };
    readonly TextBlock detail=new() {Foreground=Brushes.White,Margin=new Thickness(13,2,12,10),FontSize=14,TextWrapping=TextWrapping.NoWrap,LineHeight=21,MaxHeight=105,TextTrimming=TextTrimming.CharacterEllipsis};
    readonly ProgressBar progress=new() {IsIndeterminate=true,Height=3,BorderThickness=new Thickness(0),Background=Brushes.Transparent,Foreground=Brushes.Aquamarine};
    readonly ActivityStrip layers=new() {Height=17,Margin=new Thickness(14,0,14,8)};
    readonly Window manager;
    readonly Action toggle;
    long nextRedirect;
    readonly IntPtr owner,strip;
    IntPtr game;
    bool registered,down,parked;
    static int Owner(IntPtr h) { GetWindowThreadProcessId(h,out int process); return process; }
    public Desktop(Window manager,Action toggle)
    {
        this.manager=manager;
        this.toggle=toggle;
        owner=new WindowInteropHelper(manager).Handle;
        int dark=1;
        DwmSetWindowAttribute(owner,20,ref dark,sizeof(int));
        HwndSource.FromHwnd(owner).AddHook(Message);
        label.Foreground=Brushes.Aquamarine;label.Margin=new Thickness(13,9,13,4);
        var contents=new StackPanel();
        contents.Children.Add(progress);contents.Children.Add(label);contents.Children.Add(detail);contents.Children.Add(layers);
        hud.Content=new Border {CornerRadius=new CornerRadius(18),BorderThickness=new Thickness(1),
            BorderBrush=new SolidColorBrush(Color.FromArgb(155,163,219,242)),
            Background=new LinearGradientBrush(Color.FromArgb(223,28,55,76),Color.FromArgb(235,19,23,45),66),Child=contents};
        strip=new WindowInteropHelper(hud).EnsureHandle();
        SetStyle(strip,-20,GetStyle(strip,-20) | (IntPtr)0x08000020);
    }
    IntPtr Message(IntPtr hwnd,int msg,IntPtr id,IntPtr data,ref bool handled)
    {
        if(msg==0x312 && id==1) {
            handled=true;
            var active=GetForegroundWindow();
            if(active==owner || active==game) toggle();
        }
        return 0;
    }
    public void Update(int pid,bool playing,string status,bool running,double? fraction=null,Job job=null)
    {
        var active=GetForegroundWindow();
        bool focused=pid!=0 && Owner(active)==pid;
        if(focused && active!=game) {
            var type=new StringBuilder(64);
            GetClassName(active,type,64);
            if(type.ToString()=="UnityWndClass") game=active;
        }
        // A game using exclusive fullscreen may refuse to hide. Only redirect
        // a return to that exact player, never an unrelated foreground window.
        if(!playing && focused && active==game && manager.IsVisible && Environment.TickCount64>=nextRedirect) {
            nextRedirect=Environment.TickCount64+350;
            if(manager.WindowState==WindowState.Minimized) manager.WindowState=WindowState.Normal;
            manager.Activate();
        }
        bool relevant=active==owner || (focused && active==game);
        if(relevant && !registered) registered=RegisterHotKey(owner,1,0x4000,27);
        if(!relevant && registered) { UnregisterHotKey(owner,1); registered=false; }
        bool pressed=relevant && GetAsyncKeyState(27)<0;
        if(!registered && pressed && !down) toggle();
        down=pressed;
        if(playing && focused && active==game && ClientBounds(game,out var bounds)) {
            bool expanded=!string.IsNullOrWhiteSpace(status);
            label.Text=fraction!=null?"ESC    modAI     /     DELIVERY":running?"ESC    modAI     /     GENERATING":"ESC    modAI";
            progress.IsIndeterminate=fraction==null;
            if(fraction.HasValue) progress.Value=fraction.Value*100;
            layers.Set(job);
            layers.Visibility=job!=null?Visibility.Visible:Visibility.Collapsed;
            progress.Visibility=fraction!=null?Visibility.Visible:Visibility.Collapsed;
            detail.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
            if(detail.Text!=status) {
                detail.Text=status;
                if(expanded && SystemParameters.ClientAreaAnimation)
                    detail.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(220)));
            }
            double w=expanded?454:126,h=expanded?49+21*Math.Min(5,status.Split('\n').Length):38;
            if(job!=null)h+=25;
            void Resize(DependencyProperty p,double to) {
                double old=(double)hud.GetValue(p);
                if((double)hud.GetAnimationBaseValue(p)==to)return;
                hud.SetValue(p,to);
                if(SystemParameters.ClientAreaAnimation && hud.IsVisible)
                    hud.BeginAnimation(p,new DoubleAnimation(old,to,TimeSpan.FromMilliseconds(300)) {
                        EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
            }
            Resize(FrameworkElement.WidthProperty,w); Resize(FrameworkElement.HeightProperty,h);
            if(!hud.IsVisible) {
                hud.Show();
                if(SystemParameters.ClientAreaAnimation)
                    hud.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(180)));
            }
            SetWindowPos(strip,-1,bounds.Left+18,bounds.Top+18,0,0,0x11);
        } else if(hud.IsVisible) hud.Hide();
    }
    bool FindGame(int pid)
    {
        if(pid<=0) return false;
        if(game!=0 && Owner(game)==pid) return true;
        using var process=System.Diagnostics.Process.GetProcessById(pid);
        var candidate=process.MainWindowHandle;
        var type=new StringBuilder(64);
        if(candidate==0 || Owner(candidate)!=pid || GetClassName(candidate,type,64)==0 || type.ToString()!="UnityWndClass") return false;
        game=candidate;
        return true;
    }
    void Align(int pid)
    {
        if(!FindGame(pid) || IsIconic(game) || !GetWindowRect(game,out var rect)) return;
        manager.WindowState=WindowState.Normal;
        bool maximized=IsZoomed(game);
        var placement=new Placement {Length=Marshal.SizeOf<Placement>()};
        if(maximized && GetWindowPlacement(game,ref placement)) rect=placement.Normal;
        int w=rect.Right-rect.Left,h=rect.Bottom-rect.Top;
        if(w>=480 && h>=320 && w<=16384 && h<=16384)
            SetWindowPos(owner,0,rect.Left,rect.Top,w,h,0x10);
        if(maximized) manager.WindowState=WindowState.Maximized;
    }
    // Never parent a trusted window to mod-controlled Unity or synchronously
    // send messages into its frozen thread. Give the shell one visible window.
    public async Task ShowMenu(int pid)
    {
        Align(pid);
        manager.Show();
        manager.Activate();
        if(game==0 || Owner(game)!=pid) return;
        parked=true;
        ShowWindowAsync(game,0);
        // Process SW_HIDE while the Unity message queue is still alive.
        for(int i=0;i<12 && IsWindowVisible(game);i++) await Task.Delay(10);
    }
    public void BehindLoadingScreen(int pid)
    {
        // Unity needs a visible swap chain to prepare the first frame. Queue the
        // placement behind the manager without waiting for Unity's message pump.
        const int asyncPosition=0x4000, keepOwnerOrder=0x200, noActivate=0x10, noMove=2, noSize=1;
        if(FindGame(pid)) SetWindowPos(game,owner,0,0,0,0,asyncPosition|keepOwnerOrder|noActivate|noMove|noSize);
    }
    public void RestoreWindow(int pid,bool loading)
    {
        if(!parked || game==0 || Owner(game)!=pid) return;
        if(manager.WindowState==WindowState.Minimized) ShowWindowAsync(game,7);
        else if(manager.WindowState==WindowState.Maximized) ShowWindowAsync(game,3);
        else {
            ShowWindowAsync(game,IsZoomed(game)||IsIconic(game)?9:4);
            if(manager.WindowState==WindowState.Normal && GetWindowRect(owner,out var r))
                SetWindowPos(game,0,r.Left,r.Top,r.Right-r.Left,r.Bottom-r.Top,0x4000|0x10|0x4);
        }
        if(loading) BehindLoadingScreen(pid);
    }
    public void FocusPlayer(int pid)
    {
        if(FindGame(pid) && manager.WindowState!=WindowState.Minimized) {
            if(!IsWindowVisible(game) || IsIconic(game)) ShowWindowAsync(game,9);
            if(GetForegroundWindow()==owner || !parked) SetForegroundWindow(game);
        }
        parked=false;
    }
    public void Dispose()
    {
        if(registered) UnregisterHotKey(owner,1);
        hud.Close();
    }
}
