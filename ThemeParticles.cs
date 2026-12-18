using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using EpubReader.Services;

namespace EpubReader
{

// لایه‌ی ذرات متحرک و نورپردازی محیطی تم‌ها:
// هر یک از ۱۲ تم جدید دارای افکت کاملاً اختصاصی، فیزیک حرکت متفاوت، هندسه‌ی مجزا و هاله‌ی محیطی منحصر‌به‌فرد است.
// در سیستم‌های ضعیف (PerfHint.LowEnd) خودکار سبک‌تر می‌شه و وقتی پنجره غیرفعاله کاملاً متوقف می‌شه.
public sealed class ThemeParticleLayer : Canvas
{
	private sealed class Particle
	{
		public FrameworkElement Element;
		public TranslateTransform Fall;
		public TranslateTransform Sway;
		public RotateTransform Rotate;
		public ScaleTransform Scale;
	}

	private static readonly Random rng = new Random();
	private static readonly SineEase SmoothSine = CreateSmoothSine();
	private static readonly ExponentialEase SharpExpo = CreateSharpExpo();
	private static readonly DoubleCollection TerritoryDash = CreateTerritoryDash();

	private static DoubleCollection CreateTerritoryDash()
	{
		DoubleCollection dc = new DoubleCollection { 6.0, 4.0 };
		dc.Freeze();
		return dc;
	}

	private readonly List<Particle> particles = new List<Particle>();
	private string builtKey = "";
	private DispatcherTimer resizeTimer;
	private Window host;

	private static SineEase CreateSmoothSine()
	{
		SineEase e = new SineEase { EasingMode = EasingMode.EaseInOut };
		e.Freeze();
		return e;
	}

	private static ExponentialEase CreateSharpExpo()
	{
		ExponentialEase e = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5.0 };
		e.Freeze();
		return e;
	}

	public static bool Enabled
	{
		get { return AppSettings.Get("ThemeParticles", PerfHint.LowEnd ? "0" : "1") == "1"; }
		set { AppSettings.Set("ThemeParticles", value ? "1" : "0"); }
	}

	public ThemeParticleLayer()
	{
		IsHitTestVisible = false;
		ClipToBounds = true;
		Loaded += OnLoaded;
		Unloaded += OnUnloaded;
		SizeChanged += OnSizeChanged;
	}

	private void OnLoaded(object sender, RoutedEventArgs e)
	{
		ThemeManager.Applied -= OnThemeApplied;
		ThemeManager.Applied += OnThemeApplied;
		DetachHost();
		host = Window.GetWindow(this);
		if (host != null)
		{
			host.Activated += OnHostStateChanged;
			host.Deactivated += OnHostStateChanged;
			host.StateChanged += OnHostStateChanged;
		}
		Refresh(true);
	}

	private void DetachHost()
	{
		if (host != null)
		{
			host.Activated -= OnHostStateChanged;
			host.Deactivated -= OnHostStateChanged;
			host.StateChanged -= OnHostStateChanged;
			host = null;
		}
	}

	private void OnHostStateChanged(object sender, EventArgs e)
	{
		Refresh(false);
	}

	private void OnUnloaded(object sender, RoutedEventArgs e)
	{
		if (resizeTimer != null)
		{
			resizeTimer.Stop();
		}
		DetachHost();
		ThemeManager.Applied -= OnThemeApplied;
		Stop();
		builtKey = "";
	}

	private void OnThemeApplied(object sender, EventArgs e)
	{
		Refresh(false);
	}

	private void OnSizeChanged(object sender, SizeChangedEventArgs e)
	{
		if (resizeTimer == null)
		{
			resizeTimer = new DispatcherTimer();
			resizeTimer.Interval = TimeSpan.FromMilliseconds(400);
			resizeTimer.Tick += (object s, EventArgs a) =>
			{
				resizeTimer.Stop();
				Refresh(true);
			};
		}
		resizeTimer.Stop();
		resizeTimer.Start();
	}

	public void Refresh(bool force)
	{
		CharacterTheme ch = ThemeManager.AppliedCharacter;
		bool hostActive = (host == null) || (host.IsActive && host.WindowState != WindowState.Minimized);
		bool on = Enabled && ch != null && IsLoaded && hostActive && ActualWidth > 80.0 && ActualHeight > 80.0;
		string key = on ? (ch.Id + (ThemeManager.AppliedLight ? ".l" : ".d")) : "";
		if (!force && key == builtKey)
		{
			return;
		}
		Stop();
		builtKey = key;
		if (on)
		{
			Build(ch, ThemeManager.AppliedLight);
		}
	}

	private void Stop()
	{
		foreach (Particle p in particles)
		{
			if (p.Fall != null) { p.Fall.BeginAnimation(TranslateTransform.YProperty, null); }
			if (p.Sway != null) { p.Sway.BeginAnimation(TranslateTransform.XProperty, null); }
			if (p.Rotate != null) { p.Rotate.BeginAnimation(RotateTransform.AngleProperty, null); }
			if (p.Scale != null)
			{
				p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
				p.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
			}
			p.Element.BeginAnimation(UIElement.OpacityProperty, null);
		}
		particles.Clear();
		Children.Clear();
	}

	private static Color ParseCol(string hex)
	{
		Color c;
		if (!ThemeManager.TryParseColor(hex, out c))
		{
			c = Colors.White;
		}
		return c;
	}

	private static Color Alpha(Color c, byte a)
	{
		return Color.FromArgb(a, c.R, c.G, c.B);
	}

	private static SolidColorBrush MakeBrush(string hex)
	{
		SolidColorBrush b = new SolidColorBrush(ParseCol(hex));
		b.Freeze();
		return b;
	}

	private static Brush MakeGlowBrush(Color core, Color mid)
	{
		RadialGradientBrush g = new RadialGradientBrush();
		g.GradientStops.Add(new GradientStop(core, 0.0));
		g.GradientStops.Add(new GradientStop(mid, 0.45));
		g.GradientStops.Add(new GradientStop(Color.FromArgb(0, mid.R, mid.G, mid.B), 1.0));
		g.Freeze();
		return g;
	}

	private static Brush MakeRichGradient(Color c1, Color c2)
	{
		LinearGradientBrush g = new LinearGradientBrush(c1, c2, 45.0);
		g.Freeze();
		return g;
	}

	private static double Rand(double min, double max)
	{
		return min + rng.NextDouble() * (max - min);
	}

	private static DoubleAnimation Anim(double from, double to, double seconds)
	{
		DoubleAnimation a = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds));
		Timeline.SetDesiredFrameRate(a, PerfHint.LowEnd ? 20 : 30);
		return a;
	}

	private Particle Register(FrameworkElement el, double left, double top)
	{
		Particle p = new Particle();
		p.Element = el;
		p.Fall = new TranslateTransform();
		p.Sway = new TranslateTransform();
		p.Rotate = new RotateTransform();
		p.Scale = new ScaleTransform(1.0, 1.0);

		TransformGroup group = new TransformGroup();
		group.Children.Add(p.Scale);
		group.Children.Add(p.Rotate);
		group.Children.Add(p.Sway);
		group.Children.Add(p.Fall);
		el.RenderTransformOrigin = new Point(0.5, 0.5);
		el.RenderTransform = group;
		el.IsHitTestVisible = false;
		if (!PerfHint.LowEnd && (el.Width >= 90.0 || el.Height >= 90.0))
		{
			el.CacheMode = new BitmapCache(0.75);
		}

		SetLeft(el, left);
		SetTop(el, top);
		Children.Add(el);
		particles.Add(p);
		return p;
	}

	private Particle RegisterStatic(FrameworkElement el)
	{
		Particle p = new Particle();
		p.Element = el;
		particles.Add(p);
		return p;
	}

	private void Build(CharacterTheme ch, bool light)
	{
		ThemePalette pal = ch.Palette(light);
		Color cAccent = ParseCol(pal.Accent);
		Color cAura2 = ParseCol(pal.Aura2);
		Color cGrad1 = ParseCol(pal.Grad1);
		Color cGrad2 = ParseCol(pal.Grad2);
		Color cHot = light ? cGrad1 : Color.FromRgb(0xFF, 0xF7, 0xDF);

		SolidColorBrush b1 = MakeBrush(pal.Accent);
		SolidColorBrush b2 = MakeBrush(pal.Aura2);
		SolidColorBrush b3 = MakeBrush(light ? pal.Accent : pal.Text);

		Brush glowA = MakeGlowBrush(cHot, cAccent);
		Brush glowB = MakeGlowBrush(cGrad1, cAura2);
		Brush gradFillA = MakeRichGradient(cGrad1, cAccent);
		Brush gradFillB = MakeRichGradient(cAura2, cGrad2);

		double w = ActualWidth;
		double h = ActualHeight;
		string kind = ch.Particle;

		if (!PerfHint.LowEnd)
		{
			AddAmbientGlow(ch, pal, light, w, h);
		}

		// ۱۲ افکت کاملاً مجزا و اختصاصی برای شخصیت‌های جدید لایت‌ناول ری‌زیرو
		switch (kind)
		{
			case "hells_snipe":
				BuildHellsSnipe(cAccent, cAura2, cHot, light, w, h);
				return;
			case "yang_flame":
				BuildYangFlame(cAccent, cAura2, cGrad1, cHot, light, w, h);
				return;
			case "ambush_blade":
				BuildAmbushBlade(cAccent, cAura2, cGrad1, cGrad2, light, w, h);
				return;
			case "solar_corona":
				BuildSolarCorona(cAccent, cAura2, cGrad1, cHot, light, w, h);
				return;
			case "territory_loop":
				BuildTerritoryLoop(cAccent, cAura2, cGrad1, light, w, h);
				return;
			case "blue_lightning":
				BuildBlueLightning(cAccent, cAura2, cGrad1, cHot, light, w, h);
				return;
			case "ribbon_swirl":
				BuildRibbonSwirl(cAccent, cAura2, cGrad1, cGrad2, light, w, h);
				return;
			case "earth_bastion":
				BuildEarthBastion(cAccent, cAura2, cGrad1, cGrad2, light, w, h);
				return;
			case "arcane_sigils":
				BuildArcaneSigils(cAccent, cAura2, cGrad1, cGrad2, light, w, h);
				return;
			case "heavenly_cut":
				BuildHeavenlyCut(cAccent, cGrad1, cHot, light, w, h);
				return;
			case "divine_scales":
				BuildDivineScales(cAccent, cAura2, cGrad1, cHot, light, w, h);
				return;
			case "unseen_shadows":
				BuildUnseenShadows(cAccent, cAura2, cGrad2, light, w, h);
				return;
			case "velvet_spotlight":
				BuildVelvetSpotlight(cAccent, cAura2, cGrad1, cHot, light, w, h);
				return;
			case "fox_spirit_ledger":
				BuildFoxSpiritLedger(cAccent, cAura2, cGrad2, cHot, light, w, h);
				return;
			case "snake_shrine": BuildGlyphDrift("snake_coil", cAccent, cGrad1, cHot, light, w, h, 10, 14, 24, 14, 24, false, true); return;
			case "koyomi_bats": BuildGlyphDrift("bat_wing", cAccent, cAura2, cHot, light, w, h, 9, 14, 26, 10, 18, true, true); return;
			case "crab_stapler": BuildGlyphDrift("stapler_claw", cAccent, cGrad2, cHot, light, w, h, 11, 12, 22, 11, 19, false, false); return;
			case "sawarineko_gaze": BuildCatEyes(cAccent, cGrad1, cHot, light, w, h); return;
			case "unlimited_doll": BuildGlyphDrift("doll_peace", cAccent, cGrad1, cHot, light, w, h, 13, 10, 19, 9, 16, true, true); return;
			case "noir_deception": BuildGlyphDrift("mask_coin", cAccent, cGrad2, cHot, light, w, h, 10, 12, 20, 14, 24, false, true); return;
			case "kissshot_blood": BuildGlyphDrift("vampire_fang", cAccent, cGrad1, cHot, light, w, h, 11, 12, 22, 12, 22, true, false); return;
			case "aloha_ofuda": BuildGlyphDrift("ofuda_slip", cAccent, cGrad1, cHot, light, w, h, 10, 15, 26, 13, 22, false, true); return;
			case "shadow_eclipse": BuildGlyphDrift("ougi_fan", cAccent, cGrad2, cHot, light, w, h, 9, 16, 28, 15, 26, false, true); return;
			case "medusa_serpents": BuildMedusaSerpents(cAccent, cGrad1, cAura2, cHot, light, w, h); return;
			case "math_formula": BuildMathChalk(cAccent, cGrad1, cGrad2, cHot, light, w, h); return;
			case "lost_snail": BuildGlyphDrift("snail_shell", cAccent, cAura2, cHot, light, w, h, 10, 13, 23, 16, 26, false, true); return;
			case "rainy_devil": BuildRainyDevil(cAccent, cGrad1, cGrad2, light, w, h); return;
		}

		// افکت‌های قبلی برنامه (بدون تغییر رفتاری)
		int count = 14;
		double sizeMin = 6.0;
		double sizeMax = 12.0;
		double durMin = 10.0;
		double durMax = 20.0;
		double peak = 0.55;
		bool rising = false;
		double swayAmp = 24.0;

		switch (kind)
		{
			case "embers":
				count = 14; sizeMin = 4.0; sizeMax = 8.5; durMin = 8.0; durMax = 16.0; peak = 0.78; rising = true; swayAmp = 20.0;
				break;
			case "petals":
				count = 12; sizeMin = 11.0; sizeMax = 19.0; durMin = 13.0; durMax = 24.0; peak = 0.78; swayAmp = 48.0;
				break;
			case "sparkles":
				count = 13; sizeMin = 7.0; sizeMax = 15.0; durMin = 11.0; durMax = 22.0; peak = 0.82; rising = true; swayAmp = 16.0;
				break;
			case "coins":
				count = 12; sizeMin = 9.0; sizeMax = 16.0; durMin = 9.0; durMax = 18.0; peak = 0.82; swayAmp = 30.0;
				break;
			case "orbs":
				count = 14; sizeMin = 8.0; sizeMax = 16.0; durMin = 12.0; durMax = 24.0; peak = 0.82; rising = true; swayAmp = 22.0;
				break;
			case "butterflies":
				count = 6; sizeMin = 17.0; sizeMax = 27.0; durMin = 16.0; durMax = 28.0; peak = 0.78; rising = true; swayAmp = 60.0;
				break;
			case "leaves":
				count = 16; sizeMin = 10.0; sizeMax = 20.0; durMin = 10.0; durMax = 22.0; peak = 0.88; swayAmp = 48.0;
				break;
			case "ash":
				count = 20; sizeMin = 3.5; sizeMax = 9.0; durMin = 14.0; durMax = 28.0; peak = 0.62; swayAmp = 24.0;
				break;
			case "snow":
				count = 18; sizeMin = 5.5; sizeMax = 12.0; durMin = 12.0; durMax = 24.0; peak = 0.85; swayAmp = 28.0;
				break;
		}
		bool inferno = ch.Id == "reif";
		if (inferno)
		{
			count = 22; sizeMin = 4.5; sizeMax = 11.0; durMin = 5.5; durMax = 12.0; peak = 0.92; swayAmp = 28.0;
		}
		if (light) { peak = peak * 0.78; }
		if (PerfHint.LowEnd) { count = Math.Max(4, count / 2); }

		for (int i = 0; i < count; i++)
		{
			bool backLayer = (i % 5 == 0 || i % 5 == 2);
			double depthScale = backLayer ? 0.68 : 1.05;
			double depthAlpha = backLayer ? 0.56 : 1.0;
			double depthSpeed = backLayer ? 1.32 : 0.95;

			double size = Rand(sizeMin, sizeMax) * depthScale;
			double dur = Rand(durMin, durMax) * depthSpeed;
			double delay = -Rand(0.0, dur);
			double itemPeak = peak * depthAlpha;

			FrameworkElement el;
			Brush fill = (i % 3 == 0) ? (Brush)b2 : ((i % 3 == 1) ? (Brush)b1 : (Brush)b3);

			if (kind == "embers")
			{
				Ellipse dot = new Ellipse();
				dot.Width = size * 1.35;
				dot.Height = size * 1.35;
				dot.Fill = (i % 3 == 0) ? glowB : glowA;
				el = dot;
			}
			else if (kind == "orbs")
			{
				Ellipse orb = new Ellipse();
				orb.Width = size * 1.25;
				orb.Height = size * 1.25;
				orb.Fill = (i % 2 == 0) ? glowA : glowB;
				el = orb;
			}
			else
			{
				string glyph = "spark";
				Geometry data;
				if (kind == "petals") { glyph = "petal"; }
				else if (kind == "snow") { glyph = "snow"; }
				else if (kind == "leaves") { glyph = "leaf"; }
				else if (kind == "ash") { glyph = "shard"; }
				else if (kind == "coins") { glyph = "coin"; }

				if (kind == "butterflies")
				{
					data = ch.Emblem;
					fill = (i % 2 == 0) ? gradFillA : gradFillB;
				}
				else
				{
					data = CharacterThemes.Glyph(glyph);
					if (kind == "petals" || kind == "leaves" || kind == "coins")
					{
						fill = (i % 2 == 0) ? gradFillA : gradFillB;
					}
					else if (kind == "sparkles")
					{
						fill = (i % 3 == 0) ? glowB : ((i % 2 == 0) ? glowA : (Brush)b3);
					}
					else if (kind == "ash")
					{
						fill = (i % 9 == 0) ? (Brush)b2 : ((i % 2 == 0) ? (Brush)b1 : (Brush)b3);
					}
				}
				Path shape = new Path();
				shape.Data = data;
				shape.Stretch = Stretch.Uniform;
				shape.Width = size;
				shape.Height = size;
				shape.Fill = fill;
				el = shape;
			}

			Particle p = Register(el, Rand(0.0, w), 0.0);
			el.Opacity = 0.0;

			DoubleAnimation fall = rising ? Anim(h + 30.0, -40.0, dur) : Anim(-40.0, h + 30.0, dur);
			fall.RepeatBehavior = RepeatBehavior.Forever;
			fall.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, fall);

			DoubleAnimationUsingKeyFrames fade = new DoubleAnimationUsingKeyFrames();
			fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			fade.KeyFrames.Add(new LinearDoubleKeyFrame(itemPeak, KeyTime.FromPercent(0.14)));
			fade.KeyFrames.Add(new LinearDoubleKeyFrame(itemPeak, KeyTime.FromPercent(0.86)));
			fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			fade.Duration = TimeSpan.FromSeconds(dur);
			fade.RepeatBehavior = RepeatBehavior.Forever;
			fade.BeginTime = TimeSpan.FromSeconds(delay);
			Timeline.SetDesiredFrameRate(fade, PerfHint.LowEnd ? 20 : 30);
			el.BeginAnimation(UIElement.OpacityProperty, fade);

			double amp = Rand(swayAmp * 0.4, swayAmp) * depthScale;
			DoubleAnimation sway = Anim(-amp, amp, Rand(3.2, 6.5));
			sway.AutoReverse = true;
			sway.RepeatBehavior = RepeatBehavior.Forever;
			sway.BeginTime = TimeSpan.FromSeconds(-Rand(0.0, 5.0));
			sway.EasingFunction = SmoothSine;
			p.Sway.BeginAnimation(TranslateTransform.XProperty, sway);

			if (kind == "petals" || kind == "snow" || kind == "leaves" || kind == "ash")
			{
				double dir = (rng.Next(2) == 0) ? 360.0 : -360.0;
				DoubleAnimation spin = Anim(0.0, dir, Rand(7.0, 15.0));
				spin.RepeatBehavior = RepeatBehavior.Forever;
				p.Rotate.BeginAnimation(RotateTransform.AngleProperty, spin);
			}
			else if (kind == "butterflies")
			{
				DoubleAnimation flap = Anim(1.0, 0.3, Rand(0.28, 0.45));
				flap.AutoReverse = true;
				flap.RepeatBehavior = RepeatBehavior.Forever;
				p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, flap);
			}
			else if (kind == "embers")
			{
				double flicker = inferno ? Rand(0.35, 0.85) : Rand(0.65, 1.4);
				DoubleAnimation fx = Anim(inferno ? 0.45 : 0.65, inferno ? 1.25 : 1.12, flicker);
				fx.AutoReverse = true;
				fx.RepeatBehavior = RepeatBehavior.Forever;
				p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, fx);
				p.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, fx);
			}
			else if (kind == "coins")
			{
				DoubleAnimation flip = Anim(1.0, 0.14, Rand(0.7, 1.4));
				flip.AutoReverse = true;
				flip.RepeatBehavior = RepeatBehavior.Forever;
				p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, flip);
			}
			else if (kind == "sparkles" || kind == "orbs")
			{
				double twinkleSeconds = Rand(1.1, 2.4);
				DoubleAnimation twX = Anim(0.5, 1.14, twinkleSeconds);
				twX.AutoReverse = true;
				twX.RepeatBehavior = RepeatBehavior.Forever;
				twX.EasingFunction = SmoothSine;
				p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, twX);
				DoubleAnimation twY = Anim(0.5, 1.14, twinkleSeconds);
				twY.AutoReverse = true;
				twY.RepeatBehavior = RepeatBehavior.Forever;
				twY.EasingFunction = SmoothSine;
				p.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, twY);
			}
		}
	}

	// ۱. شائولا: پرتوهای لیزریِ پرسرعت Hell's Snipe + حلقه‌های نشانه‌گیریِ سه‌نقطه‌ای عقرب سرخ
	private void BuildHellsSnipe(Color accent, Color crimson, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.72 : 1.0;
		int beams = PerfHint.LowEnd ? 5 : 10;
		LinearGradientBrush beamA = new LinearGradientBrush(hot, Alpha(accent, 0), new Point(0.5, 0.0), new Point(0.5, 1.0));
		beamA.Freeze();
		LinearGradientBrush beamB = new LinearGradientBrush(crimson, Alpha(crimson, 0), new Point(0.5, 0.0), new Point(0.5, 1.0));
		beamB.Freeze();

		for (int i = 0; i < beams; i++)
		{
			double len = Rand(54.0, 110.0);
			Rectangle r = new Rectangle { Width = Rand(2.0, 3.6), Height = len, RadiusX = 1.5, RadiusY = 1.5, Fill = (i % 3 == 0) ? beamB : beamA };
			double angle = Rand(-34.0, 34.0);
			double rad = angle * Math.PI / 180.0;
			double dist = h + len + 120.0;
			double dur = Rand(1.6, 3.2);
			double delay = -Rand(0.0, dur * 1.4);

			Particle p = Register(r, Rand(w * 0.06, w * 0.94), 0.0);
			p.Rotate.Angle = angle;

			DoubleAnimation moveY = Anim(h + 60.0, -len - 60.0, dur);
			moveY.RepeatBehavior = RepeatBehavior.Forever;
			moveY.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, moveY);

			DoubleAnimation moveX = Anim(0.0, Math.Sin(rad) * dist * 0.55, dur);
			moveX.RepeatBehavior = RepeatBehavior.Forever;
			moveX.BeginTime = TimeSpan.FromSeconds(delay);
			p.Sway.BeginAnimation(TranslateTransform.XProperty, moveX);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.9 * k, KeyTime.FromPercent(0.18)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.75 * k, KeyTime.FromPercent(0.7)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			r.BeginAnimation(UIElement.OpacityProperty, op);
		}

		// نشانگرهای هدف‌گیری سه‌نقطه‌ای (مثل چشم‌های عقرب شائولا)
		int reticles = PerfHint.LowEnd ? 2 : 4;
		Brush ringBrush = MakeBrush(ThemeManager.ToHex(crimson));
		for (int i = 0; i < reticles; i++)
		{
			Grid ret = new Grid { Width = 28.0, Height = 28.0 };
			ret.Children.Add(new Ellipse { Width = 24.0, Height = 24.0, Stroke = ringBrush, StrokeThickness = 1.1, Opacity = 0.7 });
			for (int d = 0; d < 3; d++)
			{
				double a = (d * 120.0 - 90.0) * Math.PI / 180.0;
				Ellipse dot = new Ellipse { Width = 4.0, Height = 4.0, Fill = ringBrush };
				dot.Margin = new Thickness(12.0 + Math.Cos(a) * 11.0 - 2.0, 12.0 + Math.Sin(a) * 11.0 - 2.0, 0, 0);
				dot.HorizontalAlignment = HorizontalAlignment.Left;
				dot.VerticalAlignment = VerticalAlignment.Top;
				ret.Children.Add(dot);
			}
			Particle p = Register(ret, Rand(60.0, Math.Max(80.0, w - 80.0)), Rand(50.0, Math.Max(80.0, h - 80.0)));
			double dur = Rand(3.2, 5.2);
			double delay = -Rand(0.0, dur);
			DoubleAnimation sc = Anim(1.6, 0.75, dur);
			sc.RepeatBehavior = RepeatBehavior.Forever;
			sc.BeginTime = TimeSpan.FromSeconds(delay);
			sc.EasingFunction = SharpExpo;
			p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
			p.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
			DoubleAnimation spin = Anim(0.0, 120.0, dur);
			spin.RepeatBehavior = RepeatBehavior.Forever;
			spin.BeginTime = TimeSpan.FromSeconds(delay);
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, spin);
			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.75 * k, KeyTime.FromPercent(0.2)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.65)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			ret.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// ۲. وینسنت ولاچیا: شعله‌های باریک و سلطنتی شمشیر یانگ که آرام و باشکوه از زمین برمی‌خیزند
	private void BuildYangFlame(Color crimson, Color gold, Color grad1, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.70 : 1.0;
		int count = PerfHint.LowEnd ? 6 : 12;
		LinearGradientBrush flameA = new LinearGradientBrush(hot, Alpha(crimson, 0), new Point(0.5, 0.0), new Point(0.5, 1.0));
		flameA.Freeze();
		LinearGradientBrush flameB = new LinearGradientBrush(gold, Alpha(crimson, 0), new Point(0.5, 0.0), new Point(0.5, 1.0));
		flameB.Freeze();

		Geometry bladeGeo = CharacterThemes.Glyph("yangblade");
		for (int i = 0; i < count; i++)
		{
			bool tall = (i % 2 == 0);
			double sz = tall ? Rand(22.0, 36.0) : Rand(10.0, 16.0);
			Path pth = new Path { Data = bladeGeo, Stretch = Stretch.Fill, Width = sz * 0.42, Height = sz, Fill = (i % 3 == 0) ? flameB : flameA };
			double dur = Rand(5.5, 10.0);
			double delay = -Rand(0.0, dur);

			Particle p = Register(pth, Rand(0.0, w), 0.0);
			DoubleAnimation rise = Anim(h + 20.0, h * Rand(0.12, 0.48), dur);
			rise.RepeatBehavior = RepeatBehavior.Forever;
			rise.BeginTime = TimeSpan.FromSeconds(delay);
			rise.EasingFunction = SmoothSine;
			p.Fall.BeginAnimation(TranslateTransform.YProperty, rise);

			DoubleAnimation sway = Anim(-10.0, 10.0, Rand(2.2, 3.8));
			sway.AutoReverse = true;
			sway.RepeatBehavior = RepeatBehavior.Forever;
			sway.EasingFunction = SmoothSine;
			p.Sway.BeginAnimation(TranslateTransform.XProperty, sway);

			DoubleAnimation breathe = Anim(0.75, 1.25, Rand(0.8, 1.6));
			breathe.AutoReverse = true;
			breathe.RepeatBehavior = RepeatBehavior.Forever;
			p.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, breathe);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame((tall ? 0.62 : 0.85) * k, KeyTime.FromPercent(0.22)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.45 * k, KeyTime.FromPercent(0.78)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			pth.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// ۳. تاد فنگ: پرتاب چاقوهای چرخان از دو طرف + درخشش ناگهانی چنگال و دندان در سایه
	private void BuildAmbushBlade(Color orange, Color green, Color grad1, Color grad2, bool light, double w, double h)
	{
		double k = light ? 0.68 : 1.0;
		Geometry knifeGeo = CharacterThemes.Glyph("knife");
		int knives = PerfHint.LowEnd ? 4 : 8;
		Brush knifeFill = MakeRichGradient(grad1, grad2);

		for (int i = 0; i < knives; i++)
		{
			bool fromLeft = (i % 2 == 0);
			double sz = Rand(13.0, 20.0);
			Path kn = new Path { Data = knifeGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = knifeFill };
			double startY = Rand(h * 0.1, h * 0.85);
			double dur = Rand(3.0, 5.8);
			double delay = -Rand(0.0, dur * 1.5);

			Particle p = Register(kn, fromLeft ? -30.0 : w + 30.0, startY);
			DoubleAnimation cross = Anim(0.0, fromLeft ? (w + 60.0) : -(w + 60.0), dur);
			cross.RepeatBehavior = RepeatBehavior.Forever;
			cross.BeginTime = TimeSpan.FromSeconds(delay);
			p.Sway.BeginAnimation(TranslateTransform.XProperty, cross);

			DoubleAnimation drop = Anim(0.0, Rand(-30.0, 75.0), dur);
			drop.RepeatBehavior = RepeatBehavior.Forever;
			drop.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, drop);

			DoubleAnimation spin = Anim(0.0, fromLeft ? 720.0 : -720.0, Rand(0.9, 1.5));
			spin.RepeatBehavior = RepeatBehavior.Forever;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, spin);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.8 * k, KeyTime.FromPercent(0.1)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.75 * k, KeyTime.FromPercent(0.8)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			kn.BeginAnimation(UIElement.OpacityProperty, op);
		}

		// درخشش جفت‌چشم کمین‌کرده‌ی گرگینه
		int eyes = PerfHint.LowEnd ? 1 : 3;
		Brush eyeGreen = MakeBrush(ThemeManager.ToHex(green));
		for (int i = 0; i < eyes; i++)
		{
			StackPanel pair = new StackPanel { Orientation = Orientation.Horizontal };
			pair.Children.Add(new Ellipse { Width = 7.0, Height = 3.2, Fill = eyeGreen, Margin = new Thickness(0, 0, 7, 0) });
			pair.Children.Add(new Ellipse { Width = 7.0, Height = 3.2, Fill = eyeGreen });
			Particle p = Register(pair, Rand(40.0, Math.Max(60.0, w - 70.0)), Rand(40.0, Math.Max(60.0, h - 70.0)));
			double dur = Rand(4.5, 7.5);
			double delay = -Rand(0.0, dur);
			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.5)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.88 * k, KeyTime.FromPercent(0.62)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.76)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			pair.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// ۴. پریشیلا باریل: پرتوهای تابان خورشید از گوشه‌ی بالا + حلقه‌های تاج زرشکی-طلایی
	private void BuildSolarCorona(Color crimson, Color gold, Color grad1, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.58 : 1.0;
		// پرتوهای نور خورشید که آرام می‌چرخند
		int rayCount = PerfHint.LowEnd ? 3 : 5;
		LinearGradientBrush rayBrush = new LinearGradientBrush(Alpha(gold, (byte)(52 * k)), Alpha(crimson, 0), new Point(0.5, 0.0), new Point(0.5, 1.0));
		rayBrush.Freeze();
		for (int i = 0; i < rayCount; i++)
		{
			Rectangle ray = new Rectangle { Width = Rand(26.0, 56.0), Height = Math.Max(w, h) * 0.95, Fill = rayBrush };
			Particle p = Register(ray, w - 40.0, -30.0);
			ray.RenderTransformOrigin = new Point(0.5, 0.0);
			double baseAngle = 16.0 + i * 16.0;
			DoubleAnimation sweep = Anim(baseAngle - 8.0, baseAngle + 8.0, Rand(7.0, 12.0));
			sweep.AutoReverse = true;
			sweep.RepeatBehavior = RepeatBehavior.Forever;
			sweep.EasingFunction = SmoothSine;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, sweep);

			DoubleAnimation pulse = Anim(0.28, 0.85, Rand(4.0, 7.0));
			pulse.AutoReverse = true;
			pulse.RepeatBehavior = RepeatBehavior.Forever;
			pulse.EasingFunction = SmoothSine;
			ray.BeginAnimation(UIElement.OpacityProperty, pulse);
		}

		// حلقه‌های طلایی-زرشکی تاج خورشید
		int rings = PerfHint.LowEnd ? 2 : 3;
		Brush ringBrush = MakeBrush(ThemeManager.ToHex(gold));
		for (int i = 0; i < rings; i++)
		{
			Ellipse ring = new Ellipse { Width = 140.0, Height = 140.0, Stroke = ringBrush, StrokeThickness = 1.6 };
			Particle p = Register(ring, w - 75.0, -65.0);
			double dur = 6.5;
			double delay = -i * (dur / rings);
			DoubleAnimation sc = Anim(0.4, 2.8, dur);
			sc.RepeatBehavior = RepeatBehavior.Forever;
			sc.BeginTime = TimeSpan.FromSeconds(delay);
			p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
			p.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.5 * k, KeyTime.FromPercent(0.2)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			ring.BeginAnimation(UIElement.OpacityProperty, op);
		}

		// درخشش‌های سلطنتی معلق
		Geometry sunGeo = CharacterThemes.Glyph("sunray");
		Brush sunGlow = MakeGlowBrush(hot, crimson);
		int sparks = PerfHint.LowEnd ? 4 : 8;
		for (int i = 0; i < sparks; i++)
		{
			double sz = Rand(10.0, 18.0);
			Path sp = new Path { Data = sunGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = (i % 2 == 0) ? sunGlow : ringBrush };
			Particle p = Register(sp, Rand(0.0, w), Rand(0.0, h));
			DoubleAnimation spin = Anim(0.0, 360.0, Rand(10.0, 20.0));
			spin.RepeatBehavior = RepeatBehavior.Forever;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, spin);
			DoubleAnimation tw = Anim(0.2, 0.9 * k, Rand(1.8, 3.6));
			tw.AutoReverse = true;
			tw.RepeatBehavior = RepeatBehavior.Forever;
			tw.EasingFunction = SmoothSine;
			sp.BeginAnimation(UIElement.OpacityProperty, tw);
		}
	}

	// ۵. آلدباران (آل): حلقه‌های خط‌چینِ قلمرو + ستاره‌های چشمک‌زن + گلیچ بازگشت زمانی
	private void BuildTerritoryLoop(Color amber, Color starBlue, Color grad1, bool light, double w, double h)
	{
		double k = light ? 0.72 : 1.0;
		// حلقه‌های بازشونده‌ی قلمرو (Territory)
		int zones = PerfHint.LowEnd ? 2 : 4;
		Brush ringBrushA = MakeBrush(ThemeManager.ToHex(amber));
		Brush ringBrushB = MakeBrush(ThemeManager.ToHex(starBlue));
		for (int i = 0; i < zones; i++)
		{
			Ellipse zone = new Ellipse
			{
				Width = 100.0,
				Height = 100.0,
				Stroke = (i % 2 == 0) ? ringBrushA : ringBrushB,
				StrokeThickness = 1.4,
				StrokeDashArray = TerritoryDash
			};
			Particle p = Register(zone, Rand(50.0, Math.Max(70.0, w - 130.0)), Rand(50.0, Math.Max(70.0, h - 130.0)));
			double dur = Rand(5.0, 8.5);
			double delay = -Rand(0.0, dur);
			DoubleAnimation sc = Anim(0.35, 2.2, dur);
			sc.RepeatBehavior = RepeatBehavior.Forever;
			sc.BeginTime = TimeSpan.FromSeconds(delay);
			p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
			p.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);

			DoubleAnimation spin = Anim(0.0, (i % 2 == 0) ? 180.0 : -180.0, dur * 2.0);
			spin.RepeatBehavior = RepeatBehavior.Forever;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, spin);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.65 * k, KeyTime.FromPercent(0.18)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.35 * k, KeyTime.FromPercent(0.7)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			zone.BeginAnimation(UIElement.OpacityProperty, op);
		}

		// ستاره‌های آلدباران با گلیچ بازگشت زمانی
		Geometry starGeo = CharacterThemes.Glyph("alstar");
		int stars = PerfHint.LowEnd ? 6 : 12;
		for (int i = 0; i < stars; i++)
		{
			double sz = Rand(8.0, 15.0);
			Path st = new Path { Data = starGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = (i % 3 == 0) ? ringBrushB : ringBrushA };
			Particle p = Register(st, Rand(20.0, w - 20.0), Rand(20.0, h - 20.0));
			double dur = Rand(3.0, 5.5);
			double delay = -Rand(0.0, dur);
			// پرش افقی سریع برای القای حس لوپ/بازگشت زمان
			DoubleAnimationUsingKeyFrames glitch = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			glitch.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			glitch.KeyFrames.Add(new DiscreteDoubleKeyFrame(-14.0, KeyTime.FromPercent(0.74)));
			glitch.KeyFrames.Add(new DiscreteDoubleKeyFrame(9.0, KeyTime.FromPercent(0.78)));
			glitch.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromPercent(0.82)));
			p.Sway.BeginAnimation(TranslateTransform.XProperty, glitch);

			DoubleAnimation tw = Anim(0.18, 0.9 * k, Rand(1.5, 3.0));
			tw.AutoReverse = true;
			tw.RepeatBehavior = RepeatBehavior.Forever;
			tw.EasingFunction = SmoothSine;
			st.BeginAnimation(UIElement.OpacityProperty, tw);
		}
	}

	// ۶. سسیلوس سگمونت: آذرخش‌های چندشاخه‌ی پرسرعت آبی + خط‌های پس‌تصویر افقی
	private void BuildBlueLightning(Color blue, Color sky, Color grad1, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.72 : 1.0;
		Geometry boltGeo = CharacterThemes.Glyph("cecilus_bolt");
		int bolts = PerfHint.LowEnd ? 5 : 9;
		Brush coreBrush = MakeBrush(ThemeManager.ToHex(hot));
		Brush blueBrush = MakeBrush(ThemeManager.ToHex(blue));

		for (int i = 0; i < bolts; i++)
		{
			double sz = Rand(34.0, 68.0);
			Path bolt = new Path { Data = boltGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = (i % 3 == 0) ? coreBrush : blueBrush };
			Particle p = Register(bolt, Rand(20.0, Math.Max(40.0, w - 70.0)), Rand(10.0, Math.Max(40.0, h - 70.0)));
			p.Rotate.Angle = Rand(-38.0, 38.0);
			double dur = Rand(1.8, 3.6);
			double delay = -Rand(0.0, dur);

			// چشمکِ سریع و بریده‌بریده‌ی رعدوبرق
			DoubleAnimationUsingKeyFrames flash = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			flash.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			flash.KeyFrames.Add(new LinearDoubleKeyFrame(0.95 * k, KeyTime.FromPercent(0.04)));
			flash.KeyFrames.Add(new LinearDoubleKeyFrame(0.2 * k, KeyTime.FromPercent(0.08)));
			flash.KeyFrames.Add(new LinearDoubleKeyFrame(0.85 * k, KeyTime.FromPercent(0.11)));
			flash.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.22)));
			flash.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			Timeline.SetDesiredFrameRate(flash, PerfHint.LowEnd ? 24 : 36);
			bolt.BeginAnimation(UIElement.OpacityProperty, flash);
		}

		// خطوط سرعت افقی (Afterimage)
		int streaks = PerfHint.LowEnd ? 4 : 7;
		LinearGradientBrush streakBrush = new LinearGradientBrush(Alpha(blue, 0), Alpha(sky, (byte)(210 * k)), new Point(0.0, 0.5), new Point(1.0, 0.5));
		streakBrush.Freeze();
		for (int i = 0; i < streaks; i++)
		{
			double len = Rand(90.0, 210.0);
			Rectangle line = new Rectangle { Width = len, Height = Rand(1.6, 2.8), RadiusX = 1, RadiusY = 1, Fill = streakBrush };
			double dur = Rand(0.9, 1.8);
			double delay = -Rand(0.0, dur * 2.5);
			Particle p = Register(line, -len, Rand(20.0, h - 20.0));
			DoubleAnimation zip = Anim(0.0, w + len * 2.0, dur);
			zip.RepeatBehavior = RepeatBehavior.Forever;
			zip.BeginTime = TimeSpan.FromSeconds(delay);
			p.Sway.BeginAnimation(TranslateTransform.XProperty, zip);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.85 * k, KeyTime.FromPercent(0.2)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.8)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			line.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// ۷. پترا لیت: رقص آرام روبان‌های سرخ گیلاسی و فیروزه‌ای + جرقه‌های ظریف سوزن‌دوزی
	private void BuildRibbonSwirl(Color cherry, Color cyan, Color grad1, Color grad2, bool light, double w, double h)
	{
		double k = light ? 0.78 : 1.0;
		Geometry ribGeo = CharacterThemes.Glyph("ribbon");
		Geometry sparkGeo = CharacterThemes.Glyph("star");
		Brush gradA = MakeRichGradient(grad1, cherry);
		Brush gradB = MakeRichGradient(cyan, cherry);
		int count = PerfHint.LowEnd ? 7 : 14;

		for (int i = 0; i < count; i++)
		{
			bool isRibbon = (i % 3 != 0);
			double sz = isRibbon ? Rand(15.0, 24.0) : Rand(7.0, 12.0);
			Path el = new Path { Data = isRibbon ? ribGeo : sparkGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = (i % 2 == 0) ? gradA : gradB };
			double dur = Rand(10.0, 19.0);
			double delay = -Rand(0.0, dur);
			Particle p = Register(el, Rand(0.0, w), 0.0);

			DoubleAnimation fall = Anim(-30.0, h + 30.0, dur);
			fall.RepeatBehavior = RepeatBehavior.Forever;
			fall.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, fall);

			double amp = isRibbon ? Rand(35.0, 75.0) : Rand(14.0, 28.0);
			DoubleAnimation sway = Anim(-amp, amp, Rand(2.8, 5.2));
			sway.AutoReverse = true;
			sway.RepeatBehavior = RepeatBehavior.Forever;
			sway.EasingFunction = SmoothSine;
			p.Sway.BeginAnimation(TranslateTransform.XProperty, sway);

			DoubleAnimation tilt = Anim(-32.0, 32.0, Rand(2.2, 4.0));
			tilt.AutoReverse = true;
			tilt.RepeatBehavior = RepeatBehavior.Forever;
			tilt.EasingFunction = SmoothSine;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, tilt);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.84 * k, KeyTime.FromPercent(0.16)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.84 * k, KeyTime.FromPercent(0.84)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			el.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// ۸. گارفیل تینزل: سپرهای شش‌ضلعی خاک که سنگین بالا می‌آیند + موج ضربه و خط پنجه‌ی ببر طلایی
	private void BuildEarthBastion(Color amber, Color emerald, Color grad1, Color grad2, bool light, double w, double h)
	{
		double k = light ? 0.72 : 1.0;
		Geometry hexGeo = CharacterThemes.Glyph("hexshield");
		Geometry clawGeo = CharacterThemes.Glyph("clawmark");
		Brush gradFill = MakeRichGradient(grad1, grad2);
		Brush amberBrush = MakeBrush(ThemeManager.ToHex(amber));
		int shields = PerfHint.LowEnd ? 5 : 10;

		for (int i = 0; i < shields; i++)
		{
			double sz = Rand(14.0, 26.0);
			Path sh = new Path { Data = hexGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = (i % 3 == 0) ? amberBrush : gradFill, Stroke = amberBrush, StrokeThickness = 0.8 };
			double dur = Rand(7.5, 14.0);
			double delay = -Rand(0.0, dur);
			Particle p = Register(sh, Rand(0.0, w), 0.0);

			DoubleAnimation rise = Anim(h + 25.0, h * Rand(0.05, 0.45), dur);
			rise.RepeatBehavior = RepeatBehavior.Forever;
			rise.BeginTime = TimeSpan.FromSeconds(delay);
			rise.EasingFunction = SharpExpo;
			p.Fall.BeginAnimation(TranslateTransform.YProperty, rise);

			DoubleAnimation spin = Anim(-20.0, 20.0, Rand(3.5, 6.0));
			spin.AutoReverse = true;
			spin.RepeatBehavior = RepeatBehavior.Forever;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, spin);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.75 * k, KeyTime.FromPercent(0.16)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.6 * k, KeyTime.FromPercent(0.76)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			sh.BeginAnimation(UIElement.OpacityProperty, op);
		}

		// خط‌های پنجه‌ی ببر طلایی
		int claws = PerfHint.LowEnd ? 1 : 2;
		for (int i = 0; i < claws; i++)
		{
			Path cl = new Path { Data = clawGeo, Stretch = Stretch.Uniform, Width = 54.0, Height = 54.0, Fill = amberBrush };
			Particle p = Register(cl, Rand(60.0, Math.Max(90.0, w - 120.0)), Rand(h * 0.25, h * 0.72));
			p.Rotate.Angle = Rand(-25.0, 25.0);
			double dur = Rand(4.2, 6.5);
			double delay = -Rand(0.0, dur);
			DoubleAnimation sc = Anim(0.6, 1.35, dur);
			sc.RepeatBehavior = RepeatBehavior.Forever;
			sc.BeginTime = TimeSpan.FromSeconds(delay);
			sc.EasingFunction = SharpExpo;
			p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, sc);
			p.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, sc);
			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.7 * k, KeyTime.FromPercent(0.12)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.36)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			cl.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// ۹. رزوال ال. میترز: دایره‌های جادویی چرخان شش‌عنصری و هتروکرومیای زرد/آبی
	private void BuildArcaneSigils(Color magenta, Color cyan, Color gold, Color blue, bool light, double w, double h)
	{
		double k = light ? 0.68 : 1.0;
		Geometry sigGeo = CharacterThemes.Glyph("sigil");
		Brush bGold = MakeBrush(ThemeManager.ToHex(gold));
		Brush bCyan = MakeBrush(ThemeManager.ToHex(cyan));
		Brush bMag = MakeBrush(ThemeManager.ToHex(magenta));
		int count = PerfHint.LowEnd ? 4 : 8;

		for (int i = 0; i < count; i++)
		{
			double sz = Rand(26.0, 48.0);
			Brush fill = (i % 3 == 0) ? bGold : ((i % 3 == 1) ? bCyan : bMag);
			Path sg = new Path { Data = sigGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = fill };
			Particle p = Register(sg, Rand(30.0, Math.Max(60.0, w - 70.0)), Rand(30.0, Math.Max(60.0, h - 70.0)));

			DoubleAnimation spin = Anim(0.0, (i % 2 == 0) ? 360.0 : -360.0, Rand(10.0, 18.0));
			spin.RepeatBehavior = RepeatBehavior.Forever;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, spin);

			DoubleAnimation floatY = Anim(-18.0, 18.0, Rand(3.5, 6.2));
			floatY.AutoReverse = true;
			floatY.RepeatBehavior = RepeatBehavior.Forever;
			floatY.EasingFunction = SmoothSine;
			p.Fall.BeginAnimation(TranslateTransform.YProperty, floatY);

			DoubleAnimation pulse = Anim(0.24, 0.72 * k, Rand(2.6, 5.0));
			pulse.AutoReverse = true;
			pulse.RepeatBehavior = RepeatBehavior.Forever;
			pulse.EasingFunction = SmoothSine;
			sg.BeginAnimation(UIElement.OpacityProperty, pulse);
		}
	}

	// ۱۰. رید آستریا: برش‌های تیز و ناگهانی فضا که مثل تیغ نورانی باز می‌شوند و محو می‌شوند
	private void BuildHeavenlyCut(Color crimson, Color whiteish, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.72 : 1.0;
		int cuts = PerfHint.LowEnd ? 4 : 8;
		LinearGradientBrush slashBrushA = new LinearGradientBrush(Alpha(crimson, 0), hot, new Point(0.0, 0.5), new Point(1.0, 0.5));
		slashBrushA.Freeze();
		LinearGradientBrush slashBrushB = new LinearGradientBrush(Alpha(crimson, 0), crimson, new Point(0.0, 0.5), new Point(1.0, 0.5));
		slashBrushB.Freeze();

		for (int i = 0; i < cuts; i++)
		{
			double len = Rand(130.0, 290.0);
			Rectangle cut = new Rectangle { Width = len, Height = (i % 2 == 0) ? 3.2 : 2.2, RadiusX = 1.5, RadiusY = 1.5, Fill = (i % 2 == 0) ? slashBrushA : slashBrushB };
			Particle p = Register(cut, Rand(20.0, Math.Max(60.0, w - len * 0.6)), Rand(30.0, Math.Max(60.0, h - 50.0)));
			p.Rotate.Angle = Rand(-48.0, 48.0);
			double dur = Rand(2.2, 4.4);
			double delay = -Rand(0.0, dur);

			DoubleAnimationUsingKeyFrames sx = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			sx.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.05, KeyTime.FromPercent(0.0)));
			sx.KeyFrames.Add(new LinearDoubleKeyFrame(1.15, KeyTime.FromPercent(0.06)));
			sx.KeyFrames.Add(new LinearDoubleKeyFrame(1.3, KeyTime.FromPercent(0.18)));
			sx.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.05, KeyTime.FromPercent(1.0)));
			p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, sx);

			DoubleAnimationUsingKeyFrames sy = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			sy.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.2, KeyTime.FromPercent(0.0)));
			sy.KeyFrames.Add(new LinearDoubleKeyFrame(2.4, KeyTime.FromPercent(0.05)));
			sy.KeyFrames.Add(new LinearDoubleKeyFrame(0.2, KeyTime.FromPercent(0.2)));
			p.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, sy);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.95 * k, KeyTime.FromPercent(0.05)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.22)));
			op.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			cut.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// ۱۱. ولکانیکا: فلس‌های درخشان اژدها + هاله‌های هم‌مرکز آسمانی-طلایی
	private void BuildDivineScales(Color azure, Color gold, Color grad1, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.68 : 1.0;
		// حلقه‌های هاله‌ی الهی اژدها در بالا
		int halos = PerfHint.LowEnd ? 1 : 2;
		Brush goldStroke = MakeBrush(ThemeManager.ToHex(gold));
		for (int i = 0; i < halos; i++)
		{
			Ellipse halo = new Ellipse { Width = 220.0 + i * 90.0, Height = 220.0 + i * 90.0, Stroke = goldStroke, StrokeThickness = 1.2, Opacity = 0.25 * k };
			Particle p = Register(halo, (w - halo.Width) * 0.5, -halo.Height * 0.58);
			DoubleAnimation breathe = Anim(0.92, 1.08, 6.0 + i * 2.0);
			breathe.AutoReverse = true;
			breathe.RepeatBehavior = RepeatBehavior.Forever;
			breathe.EasingFunction = SmoothSine;
			p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, breathe);
			p.Scale.BeginAnimation(ScaleTransform.ScaleYProperty, breathe);
		}

		// فلس‌های درخشان آسمانی که با آرامش فرو می‌ریزند
		Geometry scaleGeo = CharacterThemes.Glyph("dragonscale");
		Brush gradA = MakeRichGradient(grad1, azure);
		Brush gradB = MakeRichGradient(hot, gold);
		int count = PerfHint.LowEnd ? 7 : 14;
		for (int i = 0; i < count; i++)
		{
			double sz = Rand(10.0, 19.0);
			Path sc = new Path { Data = scaleGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = (i % 4 == 0) ? gradB : gradA };
			double dur = Rand(12.0, 22.0);
			double delay = -Rand(0.0, dur);
			Particle p = Register(sc, Rand(0.0, w), 0.0);

			DoubleAnimation fall = Anim(-30.0, h + 30.0, dur);
			fall.RepeatBehavior = RepeatBehavior.Forever;
			fall.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, fall);

			DoubleAnimation sway = Anim(-22.0, 22.0, Rand(4.0, 7.0));
			sway.AutoReverse = true;
			sway.RepeatBehavior = RepeatBehavior.Forever;
			sway.EasingFunction = SmoothSine;
			p.Sway.BeginAnimation(TranslateTransform.XProperty, sway);

			DoubleAnimation flip = Anim(1.0, 0.25, Rand(2.2, 4.2));
			flip.AutoReverse = true;
			flip.RepeatBehavior = RepeatBehavior.Forever;
			flip.EasingFunction = SmoothSine;
			p.Scale.BeginAnimation(ScaleTransform.ScaleXProperty, flip);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.8 * k, KeyTime.FromPercent(0.18)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.8 * k, KeyTime.FromPercent(0.82)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			sc.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// ۱۲. ساتلا: دست‌های خزنده‌ی سایه (Unseen Hands) که از لبه‌ی پایین می‌خزند + مه کسوف و بنفش آمیتیست
	private void BuildUnseenShadows(Color amethyst, Color deepViolet, Color grad2, bool light, double w, double h)
	{
		double k = light ? 0.62 : 1.0;
		Geometry handGeo = CharacterThemes.Glyph("unseen_hand");
		Brush darkHand = new SolidColorBrush(light ? Alpha(deepViolet, 110) : Color.FromArgb(200, 0x0A, 0x04, 0x12));
		darkHand.Freeze();
		Brush violetStroke = MakeBrush(ThemeManager.ToHex(amethyst));

		int hands = PerfHint.LowEnd ? 4 : 7;
		for (int i = 0; i < hands; i++)
		{
			double sz = Rand(38.0, 68.0);
			Path hand = new Path { Data = handGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz * 1.15, Fill = darkHand, Stroke = violetStroke, StrokeThickness = 1.0 };
			double x = (i + 0.5) * (w / hands) - sz * 0.5 + Rand(-24.0, 24.0);
			Particle p = Register(hand, x, h - sz * 0.85);

			DoubleAnimation creep = Anim(sz * 0.45, -sz * 0.25, Rand(4.2, 7.6));
			creep.AutoReverse = true;
			creep.RepeatBehavior = RepeatBehavior.Forever;
			creep.BeginTime = TimeSpan.FromSeconds(-Rand(0.0, 5.0));
			creep.EasingFunction = SmoothSine;
			p.Fall.BeginAnimation(TranslateTransform.YProperty, creep);

			DoubleAnimation curl = Anim(-12.0, 12.0, Rand(3.5, 6.2));
			curl.AutoReverse = true;
			curl.RepeatBehavior = RepeatBehavior.Forever;
			curl.EasingFunction = SmoothSine;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, curl);

			DoubleAnimation pulse = Anim(0.32 * k, 0.86 * k, Rand(3.0, 5.8));
			pulse.AutoReverse = true;
			pulse.RepeatBehavior = RepeatBehavior.Forever;
			pulse.EasingFunction = SmoothSine;
			hand.BeginAnimation(UIElement.OpacityProperty, pulse);
		}

		// مه تاریک و ذره‌های آمیتیست معلق
		Brush mistBrush = MakeGlowBrush(Alpha(amethyst, (byte)(150 * k)), deepViolet);
		int wisps = PerfHint.LowEnd ? 5 : 10;
		for (int i = 0; i < wisps; i++)
		{
			double sz = Rand(18.0, 34.0);
			Ellipse orb = new Ellipse { Width = sz, Height = sz, Fill = mistBrush };
			double dur = Rand(9.0, 16.0);
			double delay = -Rand(0.0, dur);
			Particle p = Register(orb, Rand(0.0, w), 0.0);
			DoubleAnimation rise = Anim(h + 20.0, h * Rand(0.15, 0.6), dur);
			rise.RepeatBehavior = RepeatBehavior.Forever;
			rise.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, rise);

			DoubleAnimation sway = Anim(-30.0, 30.0, Rand(3.2, 6.0));
			sway.AutoReverse = true;
			sway.RepeatBehavior = RepeatBehavior.Forever;
			sway.EasingFunction = SmoothSine;
			p.Sway.BeginAnimation(TranslateTransform.XProperty, sway);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.55 * k, KeyTime.FromPercent(0.2)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			orb.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// نورپردازی محیطی اختصاصی هر تم (گرادیان‌های مجزا: گوشه‌ای، دوقلو، آسمانی، یا سایه‌ی عمیق)
	private void AddAmbientGlow(CharacterTheme ch, ThemePalette pal, bool light, double w, double h)
	{
		Color c1 = ParseCol(pal.Aura1);
		Color c2 = ParseCol(pal.Aura2);
		Color accent = ParseCol(pal.Accent);
		double k = light ? 0.48 : 1.0;

		// رزوال: دو هاله‌ی هتروکرومیک چپ (طلایی) و راست (آبی)
		if (ch.Id == "roswaal")
		{
			AddCornerRadial(c1, new Point(0.0, 0.0), w * 0.55, h * 0.7, 0.0, 0.0, (byte)(66 * k));
			AddCornerRadial(c2, new Point(1.0, 1.0), w * 0.55, h * 0.7, w * 0.45, h * 0.3, (byte)(62 * k));
			return;
		}
		// پریشیلا: هاله‌ی خورشیدی درخشنده در گوشه‌ی بالا‌راست
		if (ch.Id == "priscilla")
		{
			AddCornerRadial(c1, new Point(1.0, 0.0), w * 0.68, h * 0.68, w * 0.32, 0.0, (byte)(78 * k));
			return;
		}
		// ولکانیکا: گنبد نورانی آسمانی در مرکز بالا
		if (ch.Id == "volcanica")
		{
			AddCornerRadial(c1, new Point(0.5, 0.0), w, h * 0.42, 0.0, 0.0, (byte)(68 * k));
			return;
		}

		bool fromTop = (ch.Id == "emilia" || ch.Id == "rem" || ch.Id == "ram" || ch.Id == "julius" || ch.Id == "aurora"
			|| ch.Id == "cecilus" || ch.Id == "aldebaran");
		bool inferno = (ch.Id == "reif");
		bool shadowVoid = (ch.Id == "satella");

		double bandHeight = (inferno || shadowVoid) ? Math.Max(130.0, h * 0.36) : Math.Max(95.0, h * 0.24);
		byte midAlpha = (byte)Math.Min(255, (int)((inferno ? 72 : (shadowVoid ? 74 : 34)) * k));
		byte edgeAlpha = (byte)Math.Min(255, (int)((inferno ? 132 : (shadowVoid ? 136 : 68)) * k));

		LinearGradientBrush gb = new LinearGradientBrush();
		gb.StartPoint = new Point(0.5, 0.0);
		gb.EndPoint = new Point(0.5, 1.0);
		if (fromTop)
		{
			gb.GradientStops.Add(new GradientStop(Color.FromArgb(edgeAlpha, c1.R, c1.G, c1.B), 0.0));
			gb.GradientStops.Add(new GradientStop(Color.FromArgb(midAlpha, c2.R, c2.G, c2.B), 0.42));
			gb.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 1.0));
		}
		else
		{
			gb.GradientStops.Add(new GradientStop(Color.FromArgb(0, accent.R, accent.G, accent.B), 0.0));
			gb.GradientStops.Add(new GradientStop(Color.FromArgb(midAlpha, accent.R, accent.G, accent.B), 0.62));
			gb.GradientStops.Add(new GradientStop(Color.FromArgb(edgeAlpha, c2.R, c2.G, c2.B), 1.0));
		}
		gb.Freeze();

		Rectangle glow = new Rectangle();
		glow.Width = w;
		glow.Height = bandHeight;
		glow.Fill = gb;
		glow.IsHitTestVisible = false;
		glow.CacheMode = new BitmapCache(0.75);
		SetLeft(glow, 0.0);
		SetTop(glow, fromTop ? 0.0 : (h - bandHeight));
		Children.Add(glow);

		DoubleAnimation pulse = Anim(inferno ? 0.55 : 0.48, 1.0, inferno ? 3.2 : 4.8);
		Timeline.SetDesiredFrameRate(pulse, inferno ? 15 : 12);
		pulse.AutoReverse = true;
		pulse.RepeatBehavior = RepeatBehavior.Forever;
		pulse.EasingFunction = SmoothSine;
		glow.BeginAnimation(UIElement.OpacityProperty, pulse);

		RegisterStatic(glow);
	}

	private void AddCornerRadial(Color col, Point origin, double rw, double rh, double left, double top, byte maxAlpha)
	{
		RadialGradientBrush rb = new RadialGradientBrush();
		rb.Center = origin;
		rb.GradientOrigin = origin;
		rb.RadiusX = 0.85;
		rb.RadiusY = 0.85;
		rb.GradientStops.Add(new GradientStop(Color.FromArgb(maxAlpha, col.R, col.G, col.B), 0.0));
		rb.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(maxAlpha * 0.35), col.R, col.G, col.B), 0.5));
		rb.GradientStops.Add(new GradientStop(Color.FromArgb(0, col.R, col.G, col.B), 1.0));
		rb.Freeze();

		Rectangle rect = new Rectangle { Width = rw, Height = rh, Fill = rb, IsHitTestVisible = false, CacheMode = new BitmapCache(0.75) };
		SetLeft(rect, left);
		SetTop(rect, top);
		Children.Add(rect);

		DoubleAnimation pulse = Anim(0.55, 1.0, 5.2);
		Timeline.SetDesiredFrameRate(pulse, 12);
		pulse.AutoReverse = true;
		pulse.RepeatBehavior = RepeatBehavior.Forever;
		pulse.EasingFunction = SmoothSine;
		rect.BeginAnimation(UIElement.OpacityProperty, pulse);
		RegisterStatic(rect);
	}
	// ۱۳. ناتسومی شوارتز: نورهای نورافکن صحنه + بادبزن‌های ابریشمی + جرقه‌های زمردی و طلایی
	private void BuildVelvetSpotlight(Color magenta, Color emerald, Color gold, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.62 : 1.0;

		// دو نورافکن مورب نمایشی از گوشه‌های بالا
		int beams = PerfHint.LowEnd ? 1 : 2;
		for (int i = 0; i < beams; i++)
		{
			LinearGradientBrush lg = new LinearGradientBrush(
				Alpha(i == 0 ? magenta : gold, (byte)(52 * k)),
				Color.FromArgb(0, 0, 0, 0),
				new Point(0.5, 0.0), new Point(0.5, 1.0));
			lg.Freeze();
			Polygon beam = new Polygon
			{
				Points = new PointCollection { new Point(0, 0), new Point(110, 0), new Point(300, h * 0.92), new Point(30, h * 0.92) },
				Fill = lg,
				IsHitTestVisible = false
			};
			double bx = i == 0 ? -40.0 : w - 160.0;
			Particle p = Register(beam, bx, -20.0);
			DoubleAnimation sweep = Anim(i == 0 ? -12.0 : 12.0, i == 0 ? 10.0 : -10.0, 7.5 + i * 2.0);
			sweep.AutoReverse = true;
			sweep.RepeatBehavior = RepeatBehavior.Forever;
			sweep.EasingFunction = SmoothSine;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, sweep);
		}

		// بادبزن‌های ابریشمی که نرم تاب می‌خورند و پایین می‌آیند
		Geometry fanGeo = CharacterThemes.Glyph("silk_fan");
		Brush fanPink = MakeRichGradient(hot, magenta);
		Brush fanEmerald = MakeRichGradient(gold, emerald);
		int fans = PerfHint.LowEnd ? 6 : 12;
		for (int i = 0; i < fans; i++)
		{
			double sz = Rand(13.0, 22.0);
			Path fan = new Path { Data = fanGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = (i % 3 == 0) ? fanEmerald : fanPink };
			double dur = Rand(11.0, 20.0);
			double delay = -Rand(0.0, dur);
			Particle p = Register(fan, Rand(0.0, w), 0.0);

			DoubleAnimation fall = Anim(-30.0, h + 30.0, dur);
			fall.RepeatBehavior = RepeatBehavior.Forever;
			fall.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, fall);

			DoubleAnimation sway = Anim(-26.0, 26.0, Rand(3.2, 5.6));
			sway.AutoReverse = true;
			sway.RepeatBehavior = RepeatBehavior.Forever;
			sway.EasingFunction = SmoothSine;
			p.Sway.BeginAnimation(TranslateTransform.XProperty, sway);

			DoubleAnimation rock = Anim(-22.0, 22.0, Rand(2.4, 4.0));
			rock.AutoReverse = true;
			rock.RepeatBehavior = RepeatBehavior.Forever;
			rock.EasingFunction = SmoothSine;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, rock);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.84 * k, KeyTime.FromPercent(0.18)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.84 * k, KeyTime.FromPercent(0.82)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			fan.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// ۱۴. آناستازیا هوشین: پرهای/مه‌های سفید شال روباه (اریدنا) + ستاره‌های کاراراگی و طلای بازرگانی
	private void BuildFoxSpiritLedger(Color lavender, Color aqua, Color gold, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.65 : 1.0;

		// ریسمان‌های نرم مه سپید (اشاره به شال روباه اریدنا) که افقی شناورند
		Brush furWisp = MakeGlowBrush(Alpha(light ? lavender : Colors.White, (byte)(125 * k)), aqua);
		int wisps = PerfHint.LowEnd ? 5 : 9;
		for (int i = 0; i < wisps; i++)
		{
			double sz = Rand(20.0, 38.0);
			Ellipse orb = new Ellipse { Width = sz * 1.4, Height = sz * 0.85, Fill = furWisp };
			double dur = Rand(14.0, 24.0);
			double delay = -Rand(0.0, dur);
			Particle p = Register(orb, 0.0, Rand(40.0, Math.Max(80.0, h - 60.0)));

			DoubleAnimation drift = Anim(-60.0, w + 60.0, dur);
			drift.RepeatBehavior = RepeatBehavior.Forever;
			drift.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.XProperty, drift);

			DoubleAnimation bob = Anim(-14.0, 14.0, Rand(3.5, 6.2));
			bob.AutoReverse = true;
			bob.RepeatBehavior = RepeatBehavior.Forever;
			bob.EasingFunction = SmoothSine;
			p.Sway.BeginAnimation(TranslateTransform.YProperty, bob);

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.55 * k, KeyTime.FromPercent(0.22)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.55 * k, KeyTime.FromPercent(0.78)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			orb.BeginAnimation(UIElement.OpacityProperty, op);
		}

		// ستاره‌های چهارپر سنجاق‌سر هدیه‌ی ریکاردو و سکه‌های طلایی هوشین
		Geometry starGeo = CharacterThemes.Glyph("fox_star");
		Brush starLav = MakeRichGradient(hot, lavender);
		Brush starGold = MakeRichGradient(hot, gold);
		Brush starAqua = MakeRichGradient(hot, aqua);
		int stars = PerfHint.LowEnd ? 8 : 15;
		for (int i = 0; i < stars; i++)
		{
			double sz = Rand(8.5, 16.5);
			Brush fill = (i % 3 == 0) ? starGold : ((i % 3 == 1) ? starAqua : starLav);
			Path star = new Path { Data = starGeo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = fill };
			double dur = Rand(10.0, 19.0);
			double delay = -Rand(0.0, dur);
			Particle p = Register(star, Rand(0.0, w), 0.0);

			DoubleAnimation fall = Anim(-26.0, h + 26.0, dur);
			fall.RepeatBehavior = RepeatBehavior.Forever;
			fall.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, fall);

			DoubleAnimation spin = Anim(0.0, 360.0, Rand(8.0, 14.0));
			spin.RepeatBehavior = RepeatBehavior.Forever;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, spin);

			DoubleAnimation twinkle = Anim(0.28 * k, 0.90 * k, Rand(1.8, 3.6));
			twinkle.AutoReverse = true;
			twinkle.RepeatBehavior = RepeatBehavior.Forever;
			twinkle.EasingFunction = SmoothSine;
			star.BeginAnimation(UIElement.OpacityProperty, twinkle);
		}
	}
	// مونوگاتاری: موتور مشترکِ سبک برای گلیف‌های منحصربه‌فرد هر شخصیت
	private void BuildGlyphDrift(string glyphName, Color cA, Color cB, Color hot, bool light, double w, double h, int baseCount, double minSz, double maxSz, double minDur, double maxDur, bool rising, bool rock)
	{
		double k = light ? 0.68 : 1.0;
		Geometry geo = CharacterThemes.Glyph(glyphName);
		Brush brA = MakeRichGradient(hot, cA);
		Brush brB = MakeRichGradient(cB, cA);
		int count = PerfHint.LowEnd ? Math.Max(4, baseCount / 2) : baseCount;
		for (int i = 0; i < count; i++)
		{
			double sz = Rand(minSz, maxSz);
			Path el = new Path { Data = geo, Stretch = Stretch.Uniform, Width = sz, Height = sz, Fill = (i % 3 == 0) ? brB : brA };
			double dur = Rand(minDur, maxDur);
			double delay = -Rand(0.0, dur);
			Particle p = Register(el, Rand(0.0, w), 0.0);

			DoubleAnimation move = rising ? Anim(h + 28.0, -28.0, dur) : Anim(-28.0, h + 28.0, dur);
			move.RepeatBehavior = RepeatBehavior.Forever;
			move.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, move);

			DoubleAnimation sway = Anim(-26.0, 26.0, Rand(3.2, 6.2));
			sway.AutoReverse = true;
			sway.RepeatBehavior = RepeatBehavior.Forever;
			sway.EasingFunction = SmoothSine;
			p.Sway.BeginAnimation(TranslateTransform.XProperty, sway);

			if (rock)
			{
				DoubleAnimation rot = Anim(-24.0, 24.0, Rand(2.4, 4.8));
				rot.AutoReverse = true;
				rot.RepeatBehavior = RepeatBehavior.Forever;
				rot.EasingFunction = SmoothSine;
				p.Rotate.BeginAnimation(RotateTransform.AngleProperty, rot);
			}

			DoubleAnimationUsingKeyFrames op = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.84 * k, KeyTime.FromPercent(0.18)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.84 * k, KeyTime.FromPercent(0.82)));
			op.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			el.BeginAnimation(UIElement.OpacityProperty, op);
		}
	}

	// سوباسا هانه‌کاوا: چشمان کهرباییِ گربه در سایه + پنجه‌های آرام
	private void BuildCatEyes(Color amber, Color silver, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.55 : 1.0;
		Brush eyeBrush = MakeGlowBrush(Alpha(amber, (byte)(210 * k)), hot);
		int pairs = PerfHint.LowEnd ? 2 : 4;
		for (int i = 0; i < pairs; i++)
		{
			StackPanel pair = new StackPanel { Orientation = Orientation.Horizontal, IsHitTestVisible = false };
			pair.Children.Add(new Ellipse { Width = 14, Height = 19, Fill = eyeBrush, Margin = new Thickness(0, 0, 14, 0) });
			pair.Children.Add(new Ellipse { Width = 14, Height = 19, Fill = eyeBrush });
			double dur = Rand(7.0, 12.0);
			Register(pair, Rand(40, Math.Max(80, w - 80)), Rand(40, Math.Max(80, h - 80)));
			DoubleAnimationUsingKeyFrames blink = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(dur), RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(-Rand(0, dur)) };
			blink.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.0)));
			blink.KeyFrames.Add(new LinearDoubleKeyFrame(0.75 * k, KeyTime.FromPercent(0.25)));
			blink.KeyFrames.Add(new LinearDoubleKeyFrame(0.75 * k, KeyTime.FromPercent(0.45)));
			blink.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0.60)));
			blink.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1.0)));
			pair.BeginAnimation(UIElement.OpacityProperty, blink);
		}
		BuildGlyphDrift("cat_paw", silver, amber, hot, light, w, h, 8, 12, 20, 13, 21, false, true);
	}

	// نادکو مدوسا: مارهای سپید خزنده به سمت بالا با چشمان سرخ خدایی
	private void BuildMedusaSerpents(Color ivory, Color crimson, Color gold, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.65 : 1.0;
		Geometry viper = CharacterThemes.Glyph("white_viper");
		Brush whiteBr = MakeRichGradient(hot, light ? crimson : ivory);
		Brush redBr = MakeBrush(ThemeManager.ToHex(crimson));
		int count = PerfHint.LowEnd ? 7 : 13;
		for (int i = 0; i < count; i++)
		{
			double sz = Rand(16.0, 30.0);
			Path sn = new Path { Data = viper, Stretch = Stretch.Uniform, Width = sz, Height = sz * 1.2, Fill = whiteBr, Stroke = redBr, StrokeThickness = 0.8 };
			double dur = Rand(10.0, 18.0);
			double delay = -Rand(0.0, dur);
			Particle p = Register(sn, Rand(0.0, w), 0.0);
			DoubleAnimation rise = Anim(h + 36.0, -36.0, dur);
			rise.RepeatBehavior = RepeatBehavior.Forever;
			rise.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, rise);
			DoubleAnimation weave = Anim(-32.0, 32.0, Rand(2.2, 4.0));
			weave.AutoReverse = true;
			weave.RepeatBehavior = RepeatBehavior.Forever;
			weave.EasingFunction = SmoothSine;
			p.Sway.BeginAnimation(TranslateTransform.XProperty, weave);
			DoubleAnimation op = Anim(0.28 * k, 0.90 * k, Rand(2.5, 4.5));
			op.AutoReverse = true;
			op.RepeatBehavior = RepeatBehavior.Forever;
			sn.BeginAnimation(UIElement.OpacityProperty, op);
		}
		BuildGlyphDrift("fox_star", gold, crimson, hot, light, w, h, 5, 8, 13, 12, 20, true, true);
	}

	// سوداچی اویکورا: نمادهای ریاضی و حلقه‌های هندسی تخته‌سیاه
	private void BuildMathChalk(Color steel, Color amber, Color chalk, Color hot, bool light, double w, double h)
	{
		double k = light ? 0.65 : 1.0;
		Brush ringStroke = MakeBrush(ThemeManager.ToHex(Alpha(chalk, (byte)(85 * k))));
		int rings = PerfHint.LowEnd ? 1 : 2;
		for (int i = 0; i < rings; i++)
		{
			double d = 160.0 + i * 95.0;
			Ellipse ring = new Ellipse { Width = d, Height = d, Stroke = ringStroke, StrokeThickness = 1.1, StrokeDashArray = new DoubleCollection { 6, 4 }, IsHitTestVisible = false };
			Particle p = Register(ring, w - d * 0.72, h - d * 0.72);
			DoubleAnimation rot = Anim(0.0, i == 0 ? 360.0 : -360.0, 36.0 + i * 14.0);
			rot.RepeatBehavior = RepeatBehavior.Forever;
			p.Rotate.BeginAnimation(RotateTransform.AngleProperty, rot);
		}
		BuildGlyphDrift("math_sigma", steel, amber, hot, light, w, h, 11, 11, 20, 14, 24, true, true);
	}

	// سوروگا کانبارو: باران تند مایل نیمه‌شب و درخشش زرشکی اهریمن بارانی
	private void BuildRainyDevil(Color indigo, Color crimson, Color ivory, bool light, double w, double h)
	{
		double k = light ? 0.65 : 1.0;
		Brush rainBr = new LinearGradientBrush(
			Color.FromArgb(0, indigo.R, indigo.G, indigo.B),
			Alpha(ivory, (byte)(170 * k)),
			new Point(0.5, 0.0), new Point(0.5, 1.0));
		rainBr.Freeze();
		int drops = PerfHint.LowEnd ? 12 : 24;
		for (int i = 0; i < drops; i++)
		{
			Rectangle drop = new Rectangle { Width = 1.6, Height = Rand(26.0, 52.0), Fill = rainBr, IsHitTestVisible = false };
			double dur = Rand(1.1, 2.2);
			double delay = -Rand(0.0, dur);
			Particle p = Register(drop, Rand(-40.0, w + 40.0), 0.0);
			p.Rotate.Angle = 14.0;
			DoubleAnimation fall = Anim(-60.0, h + 60.0, dur);
			fall.RepeatBehavior = RepeatBehavior.Forever;
			fall.BeginTime = TimeSpan.FromSeconds(delay);
			p.Fall.BeginAnimation(TranslateTransform.YProperty, fall);
			DoubleAnimation drift = Anim(0.0, -h * 0.24, dur);
			drift.RepeatBehavior = RepeatBehavior.Forever;
			drift.BeginTime = TimeSpan.FromSeconds(delay);
			p.Sway.BeginAnimation(TranslateTransform.XProperty, drift);
		}
		BuildGlyphDrift("rain_claw", crimson, indigo, ivory, light, w, h, 6, 12, 20, 10, 16, false, false);
	}
}
}
