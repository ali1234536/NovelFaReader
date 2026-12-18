using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;

namespace EpubReader
{
    /// <summary>
    /// حرکت نرم کارت‌ها (بالا آمدن موقع hover و فشرده‌شدن موقع کلیک) + اسکرول نرم با اینرسی برای ScrollViewer.
    /// با یک Setter توی استایل فعال می‌شه (local:CardMotion.Enabled="True" و local:CardMotion.SmoothScroll="True").
    /// </summary>
    public static class CardMotion
    {
        private const double LiftY = -4.0;
        private static readonly CubicEase SmoothEase = CreateFrozenEase();

        private static CubicEase CreateFrozenEase()
        {
            CubicEase ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            ease.Freeze();
            return ease;
        }

        public static readonly DependencyProperty EnabledProperty =
            DependencyProperty.RegisterAttached("Enabled", typeof(bool), typeof(CardMotion), new PropertyMetadata(false, OnEnabledChanged));

        public static bool GetEnabled(DependencyObject obj)
        {
            return (bool)obj.GetValue(EnabledProperty);
        }

        public static void SetEnabled(DependencyObject obj, bool value)
        {
            obj.SetValue(EnabledProperty, value);
        }

        private static void OnEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            FrameworkElement el = d as FrameworkElement;
            if (el == null)
            {
                return;
            }

            el.MouseEnter -= Card_MouseEnter;
            el.MouseLeave -= Card_MouseLeave;
            el.PreviewMouseLeftButtonDown -= Card_PreviewMouseLeftButtonDown;
            el.PreviewMouseLeftButtonUp -= Card_PreviewMouseLeftButtonUp;

            if (!(bool)e.NewValue)
            {
                el.RenderTransform = Transform.Identity;
                return;
            }

            TransformGroup group = new TransformGroup();
            group.Children.Add(new ScaleTransform(1.0, 1.0));
            group.Children.Add(new TranslateTransform(0.0, 0.0));
            el.RenderTransformOrigin = new Point(0.5, 0.5);
            el.RenderTransform = group;

            el.MouseEnter += Card_MouseEnter;
            el.MouseLeave += Card_MouseLeave;
            el.PreviewMouseLeftButtonDown += Card_PreviewMouseLeftButtonDown;
            el.PreviewMouseLeftButtonUp += Card_PreviewMouseLeftButtonUp;
        }

        private static void Card_MouseEnter(object sender, MouseEventArgs e)
        {
            Animate(sender as FrameworkElement, LiftY, 1.0, 165);
        }

        private static void Card_MouseLeave(object sender, MouseEventArgs e)
        {
            Animate(sender as FrameworkElement, 0.0, 1.0, 200);
        }

        private static void Card_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement el = sender as FrameworkElement;
            if (el == null || IsFromButton(e.OriginalSource as DependencyObject, el))
            {
                return;
            }
            Animate(el, -1.0, 0.975, 80);
        }

        private static void Card_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            FrameworkElement el = sender as FrameworkElement;
            if (el == null)
            {
                return;
            }
            Animate(el, el.IsMouseOver ? LiftY : 0.0, 1.0, 130);
        }

        // کلیک روی دکمه‌ی «⋯» نباید کل کارت رو فشرده کنه
        private static bool IsFromButton(DependencyObject source, FrameworkElement root)
        {
            DependencyObject current = source;
            while (current != null && current != root)
            {
                if (current is ButtonBase)
                {
                    return true;
                }
                if (current is Visual || current is Visual3D)
                {
                    current = VisualTreeHelper.GetParent(current);
                }
                else
                {
                    current = LogicalTreeHelper.GetParent(current);
                }
            }
            return false;
        }

        private static void Animate(FrameworkElement el, double y, double scale, int milliseconds)
        {
            if (el == null)
            {
                return;
            }
            TransformGroup group = el.RenderTransform as TransformGroup;
            if (group == null || group.Children.Count < 2)
            {
                return;
            }
            ScaleTransform scaleTransform = group.Children[0] as ScaleTransform;
            TranslateTransform translate = group.Children[1] as TranslateTransform;
            if (scaleTransform == null || translate == null || group.IsFrozen)
            {
                return;
            }

            Duration duration = new Duration(TimeSpan.FromMilliseconds(milliseconds));
            DoubleAnimation aY = new DoubleAnimation(y, duration) { EasingFunction = SmoothEase };
            DoubleAnimation aSx = new DoubleAnimation(scale, duration) { EasingFunction = SmoothEase };
            DoubleAnimation aSy = new DoubleAnimation(scale, duration) { EasingFunction = SmoothEase };

            translate.BeginAnimation(TranslateTransform.YProperty, aY);
            scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, aSx);
            scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, aSy);
        }

        // ---------- اسکرول نرم با اینرسی برای ScrollViewer ----------
        public static readonly DependencyProperty SmoothScrollProperty =
            DependencyProperty.RegisterAttached("SmoothScroll", typeof(bool), typeof(CardMotion), new PropertyMetadata(false, OnSmoothScrollChanged));

        public static bool GetSmoothScroll(DependencyObject obj)
        {
            return (bool)obj.GetValue(SmoothScrollProperty);
        }

        public static void SetSmoothScroll(DependencyObject obj, bool value)
        {
            obj.SetValue(SmoothScrollProperty, value);
        }

        private sealed class SmoothScrollState
        {
            public readonly ScrollViewer Viewer;
            public double TargetOffset;
            public double CurrentOffset;
            public bool Running;
            public long LastTick;
            public readonly Stopwatch Clock = Stopwatch.StartNew();

            public SmoothScrollState(ScrollViewer viewer)
            {
                Viewer = viewer;
            }

            public void Start()
            {
                if (Running)
                {
                    return;
                }
                Running = true;
                LastTick = Clock.ElapsedTicks;
                CompositionTarget.Rendering += OnRender;
            }

            public void Stop()
            {
                if (!Running)
                {
                    return;
                }
                Running = false;
                CompositionTarget.Rendering -= OnRender;
            }

            private void OnRender(object sender, EventArgs e)
            {
                if (!Viewer.IsLoaded || !Viewer.IsVisible || Viewer.ScrollableHeight <= 0.0)
                {
                    Stop();
                    return;
                }
                long now = Clock.ElapsedTicks;
                double dt = (now - LastTick) / (double)Stopwatch.Frequency;
                LastTick = now;
                if (dt <= 0.0)
                {
                    return;
                }
                if (dt > 0.05)
                {
                    dt = 0.05;
                }
                double max = Viewer.ScrollableHeight;
                if (TargetOffset < 0.0) TargetOffset = 0.0;
                if (TargetOffset > max) TargetOffset = max;

                double diff = TargetOffset - CurrentOffset;
                if (Math.Abs(diff) < 0.35)
                {
                    CurrentOffset = TargetOffset;
                    Viewer.ScrollToVerticalOffset(CurrentOffset);
                    Stop();
                    return;
                }

                double factor = 1.0 - Math.Exp(-18.0 * dt);
                CurrentOffset += diff * factor;
                Viewer.ScrollToVerticalOffset(CurrentOffset);
            }
        }

        private static readonly ConditionalWeakTable<ScrollViewer, SmoothScrollState> smoothStates = new ConditionalWeakTable<ScrollViewer, SmoothScrollState>();

        private static void OnSmoothScrollChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ScrollViewer sv = d as ScrollViewer;
            if (sv == null)
            {
                return;
            }
            sv.PreviewMouseWheel -= ScrollViewer_PreviewMouseWheel;
            sv.Unloaded -= ScrollViewer_Unloaded;
            sv.PreviewMouseDown -= ScrollViewer_PreviewMouseDown;

            SmoothScrollState oldState;
            if (smoothStates.TryGetValue(sv, out oldState))
            {
                oldState.Stop();
                smoothStates.Remove(sv);
            }

            if (!(bool)e.NewValue || PerfHint.LowEnd)
            {
                return;
            }

            smoothStates.Add(sv, new SmoothScrollState(sv));
            sv.PreviewMouseWheel += ScrollViewer_PreviewMouseWheel;
            sv.Unloaded += ScrollViewer_Unloaded;
            sv.PreviewMouseDown += ScrollViewer_PreviewMouseDown;
        }

        private static void ScrollViewer_Unloaded(object sender, RoutedEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer;
            SmoothScrollState st;
            if (sv != null && smoothStates.TryGetValue(sv, out st))
            {
                st.Stop();
            }
        }

        private static void ScrollViewer_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            ScrollViewer sv = sender as ScrollViewer;
            SmoothScrollState st;
            if (sv != null && smoothStates.TryGetValue(sv, out st))
            {
                // اگر کاربر خودش نوار اسکرول رو گرفت، انیمیشن چرخ ماوس متوقف بشه
                st.Stop();
            }
        }

        private static void ScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.Handled || Keyboard.Modifiers == ModifierKeys.Control)
            {
                return;
            }
            ScrollViewer sv = sender as ScrollViewer;
            if (sv == null || sv.ScrollableHeight <= 0.0)
            {
                return;
            }
            SmoothScrollState st;
            if (!smoothStates.TryGetValue(sv, out st))
            {
                return;
            }
            if (!st.Running)
            {
                st.CurrentOffset = sv.VerticalOffset;
                st.TargetOffset = sv.VerticalOffset;
            }
            int lines = SystemParameters.WheelScrollLines;
            if (lines < 1) { lines = 3; }
            if (lines > 6) { lines = 6; }
            double step = -(e.Delta / 120.0) * (lines * 30.0);
            if (st.Running && (st.TargetOffset - st.CurrentOffset) * step < 0.0)
            {
                st.TargetOffset = st.CurrentOffset;
            }
            double next = st.TargetOffset + step;
            if (next < 0.0) next = 0.0;
            if (next > sv.ScrollableHeight) next = sv.ScrollableHeight;
            st.TargetOffset = next;
            st.Start();
            e.Handled = true;
        }
    }
}
