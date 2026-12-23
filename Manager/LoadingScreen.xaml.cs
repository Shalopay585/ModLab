using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ModLab;

internal partial class LoadingScreen : UserControl
{
    public LoadingScreen()
    {
        InitializeComponent();
        IsVisibleChanged+=(_,_)=>{
            bool animate=IsVisible && SystemParameters.ClientAreaAnimation;
            Orbit.BeginAnimation(RotateTransform.AngleProperty,animate ? new DoubleAnimation(0,360,TimeSpan.FromSeconds(3)) {
                RepeatBehavior=RepeatBehavior.Forever
            } : null);
            Layer.BeginAnimation(TranslateTransform.YProperty,animate ? new DoubleAnimation(0,-9,TimeSpan.FromSeconds(1.1)) {
                RepeatBehavior=RepeatBehavior.Forever,AutoReverse=true,EasingFunction=new SineEase {EasingMode=EasingMode.EaseInOut}
            } : null);
        };
    }
}
